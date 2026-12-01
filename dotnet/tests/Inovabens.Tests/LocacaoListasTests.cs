using Inovabens.Core;
using Inovabens.Core.Comum;
using Inovabens.Core.Dominio;
using Inovabens.Core.Imoveis;
using Inovabens.Core.Locacao;
using Inovabens.Core.Pessoas;
using Inovabens.Core.Servicos;
using Microsoft.Extensions.DependencyInjection;

namespace Inovabens.Tests;

/// <summary>Escolha de imóvel e busca das listas da Locação (mesmo padrão da venda).</summary>
[Collection(BancoDeTeste.Nome)]
[Trait("Categoria", "Integracao")]
public class LocacaoListasTests : IAsyncLifetime
{
    private IServiceScope _escopo = default!;
    private T S<T>() where T : notnull => _escopo.ServiceProvider.GetRequiredService<T>();

    public Task InitializeAsync()
    {
        _escopo = ExtratoComprovantesTests.Compartilhado.CreateScope();
        _escopo.ServiceProvider.GetRequiredService<ContextoConexao>().Ip = "127.0.0.1";
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _escopo.Dispose();
        return Task.CompletedTask;
    }

    private async Task<UsuarioAtual> Admin() => (await S<AuthService>().LoginAsync("admin@inovabens.com.br", BancoFixture.Senha, null)).Usuario!;
    private static string Unico(string nome) => $"{nome} {Guid.NewGuid().ToString("N")[..6]}";

    private Task<Guid> Imovel(UsuarioAtual u, FinalidadeImovel fin, SituacaoImovel sit) => S<ImoveisService>().CriarAsync(u, new ImovelForm
    {
        NomeDrive = Unico("Lista"), Titulo = Unico("Casa"), Tipo = "casa", Finalidade = fin, Situacao = sit, PrecoLocacao = 1000, PrecoVenda = 100000,
    });

    [Fact]
    public async Task Contrato_so_oferece_imovel_disponivel_para_locacao_e_sem_contrato()
    {
        var admin = await Admin();
        var livre = await Imovel(admin, FinalidadeImovel.LOCACAO, SituacaoImovel.DISPONIVEL);
        var ambos = await Imovel(admin, FinalidadeImovel.AMBOS, SituacaoImovel.DISPONIVEL);
        var soVenda = await Imovel(admin, FinalidadeImovel.VENDA, SituacaoImovel.DISPONIVEL);
        var captacao = await Imovel(admin, FinalidadeImovel.LOCACAO, SituacaoImovel.CAPTACAO);
        var comContrato = await Imovel(admin, FinalidadeImovel.LOCACAO, SituacaoImovel.DISPONIVEL);

        var loc = S<LocacaoService>();
        var form = await loc.NovoParaImovelAsync(admin, comContrato);
        form.Inicio = DatasBR.Hoje();
        form.Partes.Add(new ParteForm { PessoaId = await S<PessoasService>().CriarAsync(admin, new PessoaForm { NomeRazao = Unico("Inquilino") }), Papel = PapelContratoLocacao.LOCATARIO });
        var contrato = await loc.CriarAsync(admin, form); // rascunho já "ocupa" o imóvel

        var opcoes = S<OpcoesService>();
        var ids = (await opcoes.ImoveisParaLocacaoAsync(admin)).Select(o => o.Id).ToList();
        Assert.Contains(livre, ids);
        Assert.Contains(ambos, ids);
        Assert.DoesNotContain(soVenda, ids);
        Assert.DoesNotContain(captacao, ids);
        Assert.DoesNotContain(comContrato, ids);
        // editando o contrato, o imóvel dele continua na lista
        Assert.Contains(comContrato, (await opcoes.ImoveisParaLocacaoAsync(admin, comContrato)).Select(o => o.Id));

        // a busca da lista acha o contrato pelo código (LOC-0000) e pelo número
        var codigo = (await loc.ObterAsync(admin, contrato)).Contrato.Codigo;
        Assert.Contains(await loc.ListarAsync(admin, termo: codigo), c => c.Id == contrato);
        Assert.Contains(await loc.ListarAsync(admin, termo: int.Parse(codigo[4..]).ToString()), c => c.Id == contrato);

        // busca de chamados por código/título/imóvel: a consulta precisa traduzir para SQL (código não é coluna)
        await S<ManutencaoService>().ListarAsync(admin, new FiltroChamados(SoAbertos: false, Termo: "MAN-0001"));
        await S<ManutencaoService>().ListarAsync(admin, new FiltroChamados(SoAbertos: false, Termo: "vazamento"));
    }

    [Fact]
    public async Task Contrato_ativado_por_engano_volta_a_rascunho_sem_faturas()
    {
        var admin = await Admin();
        var imovel = await Imovel(admin, FinalidadeImovel.LOCACAO, SituacaoImovel.DISPONIVEL);
        var loc = S<LocacaoService>();
        var form = await loc.NovoParaImovelAsync(admin, imovel);
        form.Inicio = DatasBR.Hoje().AddMonths(-2);
        form.Partes.Clear();
        form.Partes.Add(new ParteForm { PessoaId = await S<PessoasService>().CriarAsync(admin, new PessoaForm { NomeRazao = Unico("Dono") }), Papel = PapelContratoLocacao.LOCADOR, Percentual = 100 });
        form.Partes.Add(new ParteForm { PessoaId = await S<PessoasService>().CriarAsync(admin, new PessoaForm { NomeRazao = Unico("Inquilino") }), Papel = PapelContratoLocacao.LOCATARIO });
        var id = await loc.CriarAsync(admin, form);
        await loc.AtivarAsync(admin, id);
        Assert.NotEmpty((await loc.ObterAsync(admin, id)).Faturas);
        Assert.Equal(SituacaoImovel.LOCADO, (await S<ImoveisService>().DetalheAsync(admin, imovel)).Dados.Situacao);

        await loc.ReverterParaRascunhoAsync(admin, id);
        var d = await loc.ObterAsync(admin, id);
        Assert.Equal(StatusContratoLocacao.RASCUNHO, d.Contrato.Status);
        Assert.Empty(d.Faturas);
        Assert.Equal(SituacaoImovel.DISPONIVEL, (await S<ImoveisService>().DetalheAsync(admin, imovel)).Dados.Situacao);
        await Assert.ThrowsAsync<RegraNegocioException>(() => loc.ReverterParaRascunhoAsync(admin, id)); // já é rascunho

        // corrige (agora o início pode mudar) e ativa de novo: faturas geradas com o dado novo
        var corrigido = await loc.FormularioAsync(admin, id);
        corrigido.Inicio = DatasBR.Hoje().AddMonths(-1);
        await loc.AtualizarAsync(admin, id, corrigido);
        await loc.AtivarAsync(admin, id);
        d = await loc.ObterAsync(admin, id);
        Assert.Equal(StatusContratoLocacao.ATIVO, d.Contrato.Status);
        Assert.Equal(CalculoLocacao.MesDe(corrigido.Inicio!.Value), d.Faturas[0].Competencia);
    }

    [Fact]
    public async Task Intermediacao_que_leva_o_aluguel_todo_recebe_sem_erro_e_estorna()
    {
        var admin = await Admin();
        var imovel = await Imovel(admin, FinalidadeImovel.LOCACAO, SituacaoImovel.DISPONIVEL);
        var loc = S<LocacaoService>();
        var form = await loc.NovoParaImovelAsync(admin, imovel);
        var hoje = DatasBR.Hoje();
        form.Inicio = new DateOnly(hoje.Year, hoje.Month, 1).AddMonths(-1);
        form.ValorAluguel = 1000;
        form.IntermediacaoValor = 5000; // primeiro aluguel inteiro fica com a imobiliária: repasse líquido zero
        form.Partes.Clear();
        form.Partes.Add(new ParteForm { PessoaId = await S<PessoasService>().CriarAsync(admin, new PessoaForm { NomeRazao = Unico("Dono") }), Papel = PapelContratoLocacao.LOCADOR, Percentual = 100 });
        form.Partes.Add(new ParteForm { PessoaId = await S<PessoasService>().CriarAsync(admin, new PessoaForm { NomeRazao = Unico("Inquilino") }), Papel = PapelContratoLocacao.LOCATARIO });
        var id = await loc.CriarAsync(admin, form);
        await loc.AtivarAsync(admin, id);
        var conta = await S<Inovabens.Core.Financeiro.FinanceiroEmpresaService>().CriarContaAsync(admin,
            new Inovabens.Core.Financeiro.ContaBancariaForm { Nome = Unico("Conta"), DataSaldoInicial = new(2020, 1, 1) });
        var f = (await loc.ObterAsync(admin, id)).Faturas[0];

        var pg = await loc.ReceberAsync(admin, f.Id, new RecebimentoLocacaoForm { Data = hoje, Principal = f.Saldo, ContaBancariaId = conta });
        var rep = Assert.Single((await loc.ObterAsync(admin, id)).Repasses);
        Assert.Equal(0, rep.Liquido);
        Assert.NotNull(rep.PagoEm); // nada a repassar: não fica pendente
        Assert.DoesNotContain(await loc.RepassesAPagarAsync(admin), r => r.Id == rep.Id);

        await loc.EstornarAsync(admin, pg); // repasse zerado não trava o estorno
        Assert.Equal(StatusFaturaLocacao.ABERTA, (await loc.ObterAsync(admin, id)).Faturas[0].Status);
    }

    [Fact]
    public async Task Faturas_em_aberto_aparecem_no_financeiro_como_a_receber_previsto()
    {
        var admin = await Admin();
        var imovel = await Imovel(admin, FinalidadeImovel.LOCACAO, SituacaoImovel.DISPONIVEL);
        var loc = S<LocacaoService>();
        var form = await loc.NovoParaImovelAsync(admin, imovel);
        form.Inicio = DatasBR.Hoje().AddMonths(-2);
        form.Partes.Clear();
        form.Partes.Add(new ParteForm { PessoaId = await S<PessoasService>().CriarAsync(admin, new PessoaForm { NomeRazao = Unico("Dono") }), Papel = PapelContratoLocacao.LOCADOR, Percentual = 100 });
        var inquilino = Unico("Inquilino");
        form.Partes.Add(new ParteForm { PessoaId = await S<PessoasService>().CriarAsync(admin, new PessoaForm { NomeRazao = inquilino }), Papel = PapelContratoLocacao.LOCATARIO });
        var id = await loc.CriarAsync(admin, form);
        await loc.AtivarAsync(admin, id);
        var faturas = (await loc.ObterAsync(admin, id)).Faturas;

        var fin = S<Inovabens.Core.Financeiro.FinanceiroEmpresaService>();
        var filtro = new Inovabens.Core.Financeiro.FiltroLancamentosEmpresa
        {
            De = faturas.Min(f => f.Vencimento), Ate = faturas.Max(f => f.Vencimento),
            Situacao = Inovabens.Core.Financeiro.SituacaoFiltroEmpresa.EM_ABERTO, Busca = inquilino,
        };
        var previstas = (await fin.LancamentosAsync(admin, filtro)).Where(l => l.ContratoLocacaoId == id).ToList();
        Assert.Equal(faturas.Count, previstas.Count);
        Assert.All(previstas, l => { Assert.True(l.Previsto); Assert.True(l.Valor > 0); Assert.Equal(inquilino, l.PessoaNome); });

        // filtro por conta bancária: previsto não tem conta, fica de fora
        filtro.ContaId = Guid.NewGuid();
        Assert.DoesNotContain(await fin.LancamentosAsync(admin, filtro), l => l.ContratoLocacaoId == id);

        // a fatura vencida entra nos atrasados do painel
        var painel = await fin.PainelAsync(admin);
        Assert.True(painel.Atrasados >= faturas.Count(f => f.Vencimento < DatasBR.Hoje()));
    }

    [Fact]
    public async Task Laudo_e_contrato_por_link_do_drive_aparecem_no_imovel()
    {
        var admin = await Admin();
        var imovel = await Imovel(admin, FinalidadeImovel.LOCACAO, SituacaoImovel.DISPONIVEL);
        var loc = S<LocacaoService>();
        var form = await loc.NovoParaImovelAsync(admin, imovel);
        form.Inicio = DatasBR.Hoje();
        form.Partes.Add(new ParteForm { PessoaId = await S<PessoasService>().CriarAsync(admin, new PessoaForm { NomeRazao = Unico("Inquilino") }), Papel = PapelContratoLocacao.LOCATARIO });
        var contrato = await loc.CriarAsync(admin, form);
        var docs = S<LocacaoDocumentosService>();
        var vist = S<VistoriaService>();
        var vistoria = await vist.CriarAsync(admin, new VistoriaForm { ContratoId = contrato, Tipo = TipoVistoria.ENTRADA });

        // só link do Google Drive (não vira porta para outro site)
        await Assert.ThrowsAsync<RegraNegocioException>(() => docs.VincularContratoAsync(admin, contrato, "https://exemplo.com/contrato.pdf"));
        await Assert.ThrowsAsync<RegraNegocioException>(() => vist.VincularLaudoAsync(admin, vistoria, "http://drive.google.com/file/d/abcdefghijkl/view"));

        const string linkContrato = "https://drive.google.com/file/d/1AbCdEfGhIjKlMnOp/view?usp=sharing";
        const string linkLaudo = "https://drive.google.com/open?id=1ZyXwVuTsRqPoNm";
        await docs.VincularContratoAsync(admin, contrato, linkContrato);
        await vist.VincularLaudoAsync(admin, vistoria, linkLaudo);

        var noImovel = Assert.Single(await docs.DoImovelAsync(admin, imovel));
        Assert.Equal(linkContrato, noImovel.ContratoLink);
        var laudo = Assert.Single(noImovel.Laudos);
        Assert.Equal(linkLaudo, laudo.Link);
        Assert.Contains("Laudo de entrada", laudo.Nome);
        Assert.Single((await vist.ListarAsync(admin, contrato)), x => x.TemLaudo);
        Assert.Equal("https://drive.google.com/uc?export=download&id=1AbCdEfGhIjKlMnOp", LinkDrive.Download(linkContrato));
        Assert.Equal("https://drive.google.com/uc?export=download&id=1ZyXwVuTsRqPoNm", LinkDrive.Download(linkLaudo));

        // link vazio remove
        await docs.VincularContratoAsync(admin, contrato, " ");
        await vist.VincularLaudoAsync(admin, vistoria, null);
        noImovel = Assert.Single(await docs.DoImovelAsync(admin, imovel));
        Assert.Null(noImovel.ContratoLink);
        Assert.Empty(noImovel.Laudos);
    }
}
