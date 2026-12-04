using System.ComponentModel.DataAnnotations;
using Inovabens.Core.Comum;
using Inovabens.Core.Dados;
using Inovabens.Core.Dominio;
using Inovabens.Core.Servicos;
using Microsoft.EntityFrameworkCore;

namespace Inovabens.Core.Locacao;

/// <summary>O que o usuário decidiu ao vender um imóvel que ainda tem locação em aberto.</summary>
public sealed class DecisaoVenda
{
    [StringLength(500, ErrorMessage = "Até 500 caracteres.")]
    public string? Justificativa { get; set; }

    /// <summary>
    /// Contrato ativo ou temporada: true = a imobiliária segue administrando para o comprador (contrato com ele como locador;
    /// temporada e reservas seguem, com ele como proprietário); false = encerra (contrato termina, reservas futuras
    /// canceladas, temporada indisponível). Null: ainda não decidiu.
    /// </summary>
    public bool? ContinuarAdministracao { get; set; }

    /// <summary>Comprador: na administração mantida, vira o locador (100% do repasse) dos contratos ativos.</summary>
    public Guid? CompradorId { get; set; }
}

public sealed record ReservaPendente(Guid Id, string Codigo, string Hospede, DateOnly Entrada, DateOnly Saida, StatusReserva Status, decimal Recebido);
public sealed record ContratoPendente(Guid Id, string Codigo, StatusContratoLocacao Status, string Locatarios);

/// <summary>Locações em aberto de um imóvel que vai ser vendido.</summary>
public sealed record PendenciasVenda(IReadOnlyList<ReservaPendente> Reservas, IReadOnlyList<ContratoPendente> Contratos, bool TemporadaAtiva = false)
{
    public bool Tem => Reservas.Count > 0 || Contratos.Count > 0 || TemporadaAtiva;
    public bool TemContratoAtivo => Contratos.Any(c => c.Status == StatusContratoLocacao.ATIVO);
    public bool TemTemporada => TemporadaAtiva || Reservas.Count > 0;
    /// <summary>Há administração a encerrar ou continuar (contrato ativo ou temporada).</summary>
    public bool PedeDecisao => TemContratoAtivo || TemTemporada;
}

/// <summary>
/// Venda de imóvel com locação: a partir da venda a imobiliária não responde mais pela locação. A temporada fica
/// indisponível (o histórico fica), as reservas futuras são canceladas com justificativa e o contrato de locação ativo é
/// encerrado ou segue sob administração (aí o imóvel volta como aluguel, Locado, e o locador passa a ser o comprador).
/// </summary>
public static class VendaComLocacao
{
    public static async Task<PendenciasVenda> PendenciasAsync(InovabensDb db, Guid imovelId)
    {
        var hoje = DatasBR.Hoje();
        var reservas = await db.TemporadaReservas.AsNoTracking()
            .Where(r => r.ImovelId == imovelId && r.Saida > hoje && (r.Status == StatusReserva.PEDIDO || r.Status == StatusReserva.CONFIRMADA))
            .OrderBy(r => r.Entrada)
            .Select(r => new
            {
                r.Id, r.Numero, r.HospedeNome, r.Entrada, r.Saida, r.Status,
                Recebido = db.TemporadaPagamentos.Where(p => p.ReservaId == r.Id && p.EstornadoEm == null).Sum(p => (decimal?)p.Valor) ?? 0,
            }).ToListAsync();
        var contratos = await db.ContratosLocacao.AsNoTracking()
            .Where(c => c.ImovelId == imovelId && (c.Status == StatusContratoLocacao.ATIVO || c.Status == StatusContratoLocacao.RASCUNHO))
            .OrderBy(c => c.Numero)
            .Select(c => new { c.Id, c.Numero, c.Status, Locatarios = c.Partes.Where(p => p.Papel == PapelContratoLocacao.LOCATARIO).Select(p => p.Pessoa!.NomeRazao).ToList() })
            .ToListAsync();
        var temporada = await db.TemporadaImoveis.AnyAsync(t => t.ImovelId == imovelId && t.Ativo);
        return new(
            [.. reservas.Select(r => new ReservaPendente(r.Id, TemporadaReserva.CodigoDe(r.Numero), r.HospedeNome, r.Entrada, r.Saida, r.Status, r.Recebido))],
            [.. contratos.Select(c => new ContratoPendente(c.Id, ContratoLocacao.CodigoDe(c.Numero), c.Status, string.Join(", ", c.Locatarios)))],
            temporada);
    }

    /// <summary>
    /// Chamado quando o imóvel passa a Vendido (ainda sem gravar). Exige a justificativa e a decisão sobre o contrato
    /// quando há locação em aberto; pode devolver o imóvel como Locado (administração continua).
    /// </summary>
    public static async Task AplicarAsync(InovabensDb db, AuditService audit, UsuarioAtual u, Imovel im, DecisaoVenda? decisao)
    {
        var p = await PendenciasAsync(db, im.Id);
        // a decisão encerra ou passa o contrato/temporada ao comprador: é mexer na locação, não só no imóvel
        if (p.Tem && !u.Pode(Permissoes.LocacaoEditar))
            throw new AcessoNegadoException("O imóvel tem locação em aberto: a venda precisa ser registrada por quem pode editar locações.");
        var just = Texto.Limpo(decisao?.Justificativa);
        if (p.Tem && just is null)
            throw new RegraNegocioException("venda", "O imóvel tem locação em aberto: informe a justificativa para seguir com a venda.");
        if (p.PedeDecisao && decisao?.ContinuarAdministracao is null)
            throw new RegraNegocioException("venda", "O imóvel tem locação em andamento: escolha encerrar ou continuar a administração.");
        var continuar = p.PedeDecisao && decisao!.ContinuarAdministracao == true;
        if (continuar && decisao!.CompradorId is null)
            throw new RegraNegocioException("venda", "Informe o comprador: ele passa a ser o locador/proprietário da locação.");
        var hoje = DatasBR.Hoje();

        if (continuar)
        {
            // segue administrando para o comprador: deixa de ser venda e vira aluguel (Locado com contrato; Disponível só temporada)
            im.Finalidade = FinalidadeImovel.LOCACAO;
            im.Situacao = p.TemContratoAtivo ? SituacaoImovel.LOCADO : SituacaoImovel.DISPONIVEL;
            var comprador = decisao!.CompradorId!.Value;
            // proprietário: o anterior fica no histórico (até ontem) e o comprador recebe os repasses da temporada
            var donos = await db.ImovelProprietarios.Where(x => x.ImovelId == im.Id && (x.FimEm == null || x.FimEm >= hoje)).ToListAsync();
            if (!donos.Any(x => x.PessoaId == comprador && x.Percentual == 100))
            {
                foreach (var d in donos) d.FimEm = hoje.AddDays(-1);
                db.ImovelProprietarios.Add(new ImovelProprietario { ImovelId = im.Id, PessoaId = comprador, Percentual = 100, Principal = true, InicioEm = hoje });
                audit.Registrar(db, u.Id, "imoveis", im.Id, "ATUALIZAR", new { proprietarios = donos.Select(x => x.PessoaId) },
                    new { proprietarios = new[] { comprador }, motivo = $"Venda com administração mantida: {just}" });
            }
            // contrato: o comprador passa a ser o locador (recebe os próximos repasses)
            foreach (var c in await db.ContratosLocacao.Where(c => c.ImovelId == im.Id && c.Status == StatusContratoLocacao.ATIVO).ToListAsync())
                await LocacaoService.TrocarLocadores(db, audit, u, c,
                    [new ParteForm { PessoaId = comprador, Papel = PapelContratoLocacao.LOCADOR, Percentual = 100 }],
                    $"Imóvel vendido; a administração continua com o comprador. Justificativa: {just}");
            return;
        }

        // encerrar: temporada indisponível (configuração e reservas antigas ficam como histórico)
        if (await db.TemporadaImoveis.SingleOrDefaultAsync(t => t.ImovelId == im.Id && t.Ativo) is { } cfg)
        {
            cfg.Ativo = false;
            audit.Registrar(db, u.Id, "temporada_imoveis", im.Id, "INDISPONIBILIZAR", new { Ativo = true }, new { cfg.Ativo, motivo = "Imóvel vendido" });
        }

        foreach (var r in await db.TemporadaReservas.Where(r => p.Reservas.Select(x => x.Id).Contains(r.Id)).ToListAsync())
        {
            var antes = r.Status;
            r.Status = StatusReserva.CANCELADA;
            r.CanceladaEm = DateTime.UtcNow;
            r.MotivoCancelamento = $"Imóvel vendido: {just}";
            r.AtualizadoEm = DateTime.UtcNow;
            audit.Registrar(db, u.Id, "temporada_reservas", r.Id, "CANCELAR", new { Status = antes }, new { r.Status, r.MotivoCancelamento });
        }

        var ids = p.Contratos.Select(c => c.Id).ToList();
        var contratos = await db.ContratosLocacao.Where(c => ids.Contains(c.Id)).ToListAsync();

        foreach (var c in contratos)
        {
            var antes = c.Copia();
            if (c.Status == StatusContratoLocacao.RASCUNHO)
            {
                c.Status = StatusContratoLocacao.CANCELADO;
            }
            else
            {
                c.Status = StatusContratoLocacao.ENCERRADO;
                c.EncerradoEm = hoje;
                // a partir da venda a cobrança é do novo proprietário; o que já venceu continua a receber
                var futuras = await db.FaturasLocacao.Where(f => f.ContratoId == c.Id && f.Status == StatusFaturaLocacao.ABERTA
                    && f.Vencimento >= hoje && !f.Pagamentos.Any(pg => pg.EstornadoEm == null)).ToListAsync();
                foreach (var f in futuras)
                {
                    f.Status = StatusFaturaLocacao.CANCELADA;
                    f.CanceladaEm = DateTime.UtcNow;
                    f.MotivoCancelamento = $"Imóvel vendido em {Texto.Data(hoje)}";
                }
                db.ContratoLocacaoHistorico.Add(new ContratoLocacaoHistorico
                {
                    ContratoId = c.Id, Tipo = TipoHistoricoLocacao.RESCISAO, Data = hoje, CriadoPor = u.Id,
                    Descricao = $"Encerrado pela venda do imóvel ({futuras.Count} fatura(s) a vencer cancelada(s)). Justificativa: {just}",
                });
            }
            c.MotivoEncerramento = $"Imóvel vendido: {just}";
            c.AtualizadoPor = u.Id;
            c.AtualizadoEm = DateTime.UtcNow;
            audit.Registrar(db, u.Id, "contratos_locacao", c.Id, "ENCERRAR_VENDA", antes, c);
        }
    }
}
