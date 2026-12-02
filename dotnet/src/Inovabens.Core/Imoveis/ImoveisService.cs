using ClosedXML.Excel;
using Inovabens.Core.Comum;
using Inovabens.Core.Dados;
using Inovabens.Core.Relatorios;
using Inovabens.Core.Dominio;
using Inovabens.Core.Servicos;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using P = Inovabens.Core.Dominio.Permissoes;

namespace Inovabens.Core.Imoveis;

/// <summary>
/// Módulo Imóveis (port de apps/api/src/imoveis/imoveis.service.ts).
/// Toda operação recebe o usuário atual: permissões e escopo (Corretor só vê os seus) são verificados aqui,
/// não apenas na tela.
/// </summary>
public sealed class ImoveisService(
    IDbContextFactory<InovabensDb> fabrica, AuditService audit, IArmazenamento armazenamento, PastasDriveService pastas,
    PublicacaoFotosService publicacao, MagnificCliente magnific, ILogger<ImoveisService> log)
{
    public const long TamanhoMaximoArquivo = 25 * 1024 * 1024;

    /* ------------------------------- CRUD ------------------------------- */

    public async Task<Paginado<ImovelListaItem>> ListarAsync(UsuarioAtual u, FiltroImoveis f)
    {
        u.Exigir(P.ImoveisVer);
        var pagina = Math.Max(1, f.Pagina);
        var tamanho = Math.Clamp(f.TamanhoPagina, 1, 100);
        await using var db = await fabrica.CreateDbContextAsync();

        var q = Filtrados(db, u, f);

        var total = await q.CountAsync();
        var itens = await q.OrderByDescending(i => i.CriadoEm)
            .Skip((pagina - 1) * tamanho).Take(tamanho)
            .Select(i => new ImovelListaItem(i.Id, i.Codigo, i.Titulo, i.Tipo, i.Situacao, i.Finalidade, i.Cidade, i.Bairro, i.Uf,
                i.PrecoVenda, i.PrecoLocacao, i.Corretor != null ? i.Corretor.Nome : null, null, i.NomeDrive))
            .ToListAsync();

        // miniatura: a foto de capa (ou a primeira foto); publicada no site, vem direto do R2, senão pelo sistema (Drive)
        var ids = itens.Select(i => i.Id).ToList();
        var fotos = await db.ImovelMidias.AsNoTracking()
            .Where(m => ids.Contains(m.ImovelId) && m.Tipo == TipoMidia.FOTO && m.ArquivoChave != null && m.ArquivoChave != "")
            .OrderByDescending(m => m.Capa).ThenBy(m => m.Ordem).ToListAsync();
        var capas = fotos.GroupBy(m => m.ImovelId).ToDictionary(g => g.Key, g => Detalhar(g.First()) is var d ? d.Miniatura ?? d.Url : null);
        // empreendimento: "7 lotes · 5 disponíveis" (áreas remanescentes não contam)
        var lotes = (await db.Imoveis.AsNoTracking()
            .Where(i => i.EmpreendimentoId != null && ids.Contains(i.EmpreendimentoId.Value) && i.ExcluidoEm == null
                && i.UnidadeTipo == TipoUnidade.Lote)
            .GroupBy(i => i.EmpreendimentoId!.Value)
            .Select(g => new { Id = g.Key, Total = g.Count(), Disponiveis = g.Count(i => i.Situacao == SituacaoImovel.DISPONIVEL) })
            .ToListAsync()).ToDictionary(x => x.Id, x => $"{x.Total} {(x.Total == 1 ? "lote" : "lotes")} · {x.Disponiveis} {(x.Disponiveis == 1 ? "disponível" : "disponíveis")}");
        itens = [.. itens.Select(i => i with { CapaUrl = capas.GetValueOrDefault(i.Id), Unidades = lotes.GetValueOrDefault(i.Id) })];
        return new Paginado<ImovelListaItem>(itens, total, pagina, tamanho);
    }

    /// <summary>
    /// Planilha da lista de imóveis com os mesmos filtros e a mesma ordem da tela, todas as páginas.
    /// Só as informações da lista (sem fotos). Corretor continua vendo apenas os seus.
    /// </summary>
    public async Task<Arquivo> ExcelListaAsync(UsuarioAtual u, FiltroImoveis f)
    {
        u.Exigir(P.ImoveisVer);
        u.Exigir(P.ImoveisExportarLista);
        await using var db = await fabrica.CreateDbContextAsync();
        var itens = await Filtrados(db, u, f).OrderByDescending(i => i.CriadoEm)
            .Select(i => new
            {
                i.Codigo, i.Titulo, i.Tipo, i.Finalidade, i.Situacao, i.Bairro, i.Cidade, i.Uf, i.PrecoVenda, i.PrecoLocacao,
                Corretor = i.Corretor != null ? i.Corretor.Nome : null,
            })
            .ToListAsync();

        using var wb = new XLWorkbook();
        static XLCellValue T(string? s) => string.IsNullOrEmpty(s) ? Blank.Value : s;
        static XLCellValue N(decimal? v) => v is { } x ? x : Blank.Value;
        var ws = RelatoriosService.Aba(wb, "Imóveis",
        [
            ("Código", 12), ("Imóvel", 40), ("Tipo", 16), ("Finalidade", 14), ("Bairro", 22), ("Cidade", 20), ("UF", 5),
            ("Situação", 16), ("Preço de venda", 16), ("Preço de locação", 16), ("Corretor", 24),
        ],
        itens.Select(i => new XLCellValue[]
        {
            i.Codigo, i.Titulo, Texto.Rotulo(i.Tipo), Texto.Rotulo(i.Finalidade), T(i.Bairro), T(i.Cidade), T(i.Uf),
            Texto.Rotulo(i.Situacao), N(i.PrecoVenda), N(i.PrecoLocacao), T(i.Corretor),
        }));
        ws.Columns(9, 10).Style.NumberFormat.Format = "#,##0.00";
        if (itens.Count > 0) ws.Range(1, 1, itens.Count + 1, 11).SetAutoFilter();

        audit.Registrar(db, u.Id, "imoveis", null, "EXPORTAR", depois: new
        {
            relatorio = "lista-imoveis", formato = "xlsx", linhas = itens.Count,
            filtros = new { f.Termo, situacao = f.Situacao?.ToString(), f.Tipo, f.Cidade, f.CorretorId },
        });
        await db.SaveChangesAsync();
        return new Arquivo(RelatoriosService.Salvar(wb), $"imoveis-{DatasBR.Hoje():yyyy-MM-dd}.xlsx", RelatoriosService.TipoXlsx);
    }

    /// <summary>Filtros comuns da lista e do mapa de imóveis (respeita o escopo do usuário).</summary>
    private static IQueryable<Imovel> Filtrados(InovabensDb db, UsuarioAtual u, FiltroImoveis f)
    {
        var q = db.Imoveis.AsNoTracking().Where(i => i.ExcluidoEm == null).VisiveisPara(u);
        // lotes ficam na aba Lotes do empreendimento; a busca (código, matrícula) ainda os encontra
        if (!f.IncluirUnidades && Texto.Limpo(f.Termo) is null) q = q.Where(i => i.EmpreendimentoId == null);
        if (!u.EscopoProprio && f.CorretorId is { } c) q = q.Where(i => i.CorretorResponsavelId == c);
        if (f.Situacao is { } s) q = q.Where(i => i.Situacao == s);
        if (f.Finalidade is { } fi) q = q.Where(i => i.Finalidade == fi);
        if (Texto.Limpo(f.Tipo) is { } tipo) q = q.Where(i => EF.Functions.Like(FuncoesBusca.Normalizar(i.Tipo), Texto.LikeIgual(tipo), @"\"));
        if (Texto.Limpo(f.Cidade) is { } cidade) q = q.Where(i => EF.Functions.Like(FuncoesBusca.Normalizar(i.Cidade!), Texto.LikeIgual(cidade), @"\"));
        if (Texto.Limpo(f.Termo) is { } termo)
        {
            var t = Texto.LikeBusca(termo);
            q = q.Where(i => EF.Functions.Like(FuncoesBusca.Normalizar(i.Titulo), t, @"\") || EF.Functions.Like(FuncoesBusca.Normalizar(i.NomeDrive), t, @"\")
                || EF.Functions.Like(FuncoesBusca.Normalizar(i.Codigo), t, @"\")
                || EF.Functions.Like(FuncoesBusca.Normalizar(i.CodigoAntigo), t, @"\")
                || EF.Functions.Like(FuncoesBusca.Normalizar(i.Bairro), t, @"\") || EF.Functions.Like(FuncoesBusca.Normalizar(i.Cidade), t, @"\")
                || EF.Functions.Like(FuncoesBusca.Normalizar(i.Logradouro), t, @"\") || EF.Functions.Like(FuncoesBusca.Normalizar(i.Matricula), t, @"\"));
        }
        return q;
    }

    /// <summary>
    /// Todos os imóveis do filtro (sem paginação), só com o necessário para o mapa. Os sem coordenadas vêm também,
    /// para a tela contar e listar o que falta localizar.
    /// </summary>
    public async Task<IReadOnlyList<ImovelMapaItem>> ListarParaMapaAsync(UsuarioAtual u, FiltroImoveis f)
    {
        u.Exigir(P.ImoveisVer);
        await using var db = await fabrica.CreateDbContextAsync();
        var itens = await Filtrados(db, u, f).OrderBy(i => i.Codigo)
            .Select(i => new ImovelMapaItem(i.Id, i.Codigo, i.Referencia, i.Titulo, i.Tipo, i.Situacao, i.Bairro, i.Cidade, i.Uf,
                i.PrecoVenda, i.PrecoLocacao, i.Latitude, i.Longitude))
            .ToListAsync();
        var ids = itens.Select(i => i.Id).ToList();
        var fotos = await db.ImovelMidias.AsNoTracking()
            .Where(m => ids.Contains(m.ImovelId) && m.Tipo == TipoMidia.FOTO && m.ArquivoChave != null && m.ArquivoChave != "")
            .OrderByDescending(m => m.Capa).ThenBy(m => m.Ordem).ToListAsync();
        var capas = fotos.GroupBy(m => m.ImovelId).ToDictionary(g => g.Key, g => Detalhar(g.First()) is var d ? d.Miniatura ?? d.Url : null);
        return [.. itens.Select(i => i with { CapaUrl = capas.GetValueOrDefault(i.Id) })];
    }

    /// <summary>Cidades onde há imóvel Disponível (entre os que o usuário vê), para o filtro.</summary>
    public async Task<IReadOnlyList<string>> CidadesAsync(UsuarioAtual u)
    {
        u.Exigir(P.ImoveisVer);
        await using var db = await fabrica.CreateDbContextAsync();
        return await db.Imoveis.AsNoTracking().Where(i => i.ExcluidoEm == null && i.Situacao == SituacaoImovel.DISPONIVEL && i.Cidade != null && i.Cidade != "")
            .VisiveisPara(u).Select(i => i.Cidade!).Distinct().OrderBy(c => c).ToListAsync();
    }

    /// <summary>
    /// Imóveis que o site público mostra: disponíveis e marcados para divulgar, com a capa entre as fotos públicas.
    /// Versão com usuário (escopo do Corretor); o site aberto usa <see cref="VitrinePublicaAsync"/>.
    /// </summary>
    public async Task<IReadOnlyList<VitrineItem>> VitrineAsync(UsuarioAtual u, FiltroVitrine f)
    {
        u.Exigir(P.ImoveisVer);
        await using var db = await fabrica.CreateDbContextAsync();
        return await Vitrine(db, db.Imoveis.AsNoTracking().VisiveisPara(u), f, site: false);
    }

    /// <summary>
    /// Vitrine do site aberto a visitantes (sem login): só imóveis disponíveis e marcados para divulgar, e só fotos
    /// públicas, servidas pela rota pública do site (site/foto/...) quando ainda não estão no R2.
    /// </summary>
    public async Task<IReadOnlyList<VitrineItem>> VitrinePublicaAsync(FiltroVitrine f, CancellationToken ct = default)
    {
        await using var db = await fabrica.CreateDbContextAsync(ct);
        return await Vitrine(db, db.Imoveis.AsNoTracking(), f, site: true);
    }

    private async Task<IReadOnlyList<VitrineItem>> Vitrine(InovabensDb db, IQueryable<Imovel> baseQ, FiltroVitrine f, bool site)
    {
        var q = baseQ.Where(i => i.ExcluidoEm == null && i.DivulgarSite && i.Situacao == SituacaoImovel.DISPONIVEL);
        if (f.Finalidade is { } fi && fi != FinalidadeImovel.AMBOS)
            q = q.Where(i => i.Finalidade == fi || i.Finalidade == FinalidadeImovel.AMBOS);
        // locado (contrato ativo) e à venda: continua na vitrine de venda, nunca na de aluguel
        if (f.Finalidade == FinalidadeImovel.LOCACAO) q = q.Where(i => !db.ContratosLocacao.Any(c => c.ImovelId == i.Id && c.Status == StatusContratoLocacao.ATIVO));
        // temporada: só os disponíveis para temporada (qualquer finalidade; o à venda também pode estar)
        if (f.Temporada) q = q.Where(i => db.TemporadaImoveis.Any(t => t.ImovelId == i.Id && t.Ativo));
        if (Texto.Limpo(f.Tipo) is { } tipo) q = q.Where(i => EF.Functions.Like(FuncoesBusca.Normalizar(i.Tipo), Texto.LikeIgual(tipo), @"\"));
        if (Texto.Limpo(f.Cidade) is { } cidade) q = q.Where(i => EF.Functions.Like(FuncoesBusca.Normalizar(i.Cidade!), Texto.LikeIgual(cidade), @"\"));
        var imoveis = await q.OrderByDescending(i => i.AtualizadoEm).Take(Math.Clamp(f.Maximo, 1, 200)).ToListAsync();

        var ids = imoveis.Select(i => i.Id).ToList();
        var fotos = await db.ImovelMidias.AsNoTracking()
            .Where(m => ids.Contains(m.ImovelId) && (m.Publica || f.Temporada && m.Temporada) && m.Tipo == TipoMidia.FOTO && m.ArquivoChave != null && m.ArquivoChave != "")
            .OrderByDescending(m => m.Capa).ThenBy(m => m.Ordem).ToListAsync();
        // temporada: a capa da temporada (ou, sem fotos marcadas, a capa de venda)
        var capas = fotos.GroupBy(m => m.ImovelId).ToDictionary(g => g.Key,
            g => (f.Temporada ? FotosDaTemporada(g).FirstOrDefault() : g.First()) is { } c && Detalhar(c, site) is var d ? d.Miniatura ?? d.Url : null);
        // empreendimento em lotes: o preço do cartão é o do lote disponível mais barato ("a partir de")
        var aPartir = await QuadroEmpreendimento.APartirDeAsync(db, ids);
        var locados = (await db.ContratosLocacao.Where(c => ids.Contains(c.ImovelId) && c.Status == StatusContratoLocacao.ATIVO)
            .Select(c => c.ImovelId).ToListAsync()).ToHashSet();
        var diarias = f.Temporada
            ? await db.TemporadaImoveis.Where(t => ids.Contains(t.ImovelId)).ToDictionaryAsync(t => t.ImovelId, t => t.Diaria)
            : [];

        // temporada: o cartão mostra o Nome do Imóvel
        return [.. imoveis.Select(i => new VitrineItem(i.Id, i.Referencia ?? i.Codigo, f.Temporada ? RegrasImovel.NomeExibicao(i.NomeDrive, i.Titulo) : i.Titulo, i.Subtipo ?? i.Tipo,
            locados.Contains(i.Id) ? FinalidadeImovel.VENDA : i.Finalidade,
            i.Cidade, i.Bairro, i.Uf, aPartir.TryGetValue(i.Id, out var min) ? min : i.PrecoVenda, locados.Contains(i.Id) ? null : i.PrecoLocacao,
            i.Quartos, i.Suites, i.Vagas, i.AreaConstruidaM2 ?? i.AreaTerrenoM2 ?? i.AreaTotalM2 ?? i.AreaUtilM2, capas.GetValueOrDefault(i.Id),
            aPartir.ContainsKey(i.Id), locados.Contains(i.Id), diarias.TryGetValue(i.Id, out var di) ? di : null))];
    }

    /// <summary>
    /// Ficha do site aberto a visitantes: null se o imóvel não está no site (excluído, indisponível ou não divulgado).
    /// Leva só o que a página pública mostra: fotos públicas, características públicas e o corretor responsável;
    /// nunca proprietários, envolvidos, documentos nem a pasta do Drive. Quadro de lotes junto (empreendimento).
    /// </summary>
    public async Task<(ImovelDetalhe Detalhe, QuadroLotes? Quadro)?> DetalhePublicoAsync(Guid id, CancellationToken ct = default)
    {
        await using var db = await fabrica.CreateDbContextAsync(ct);
        var im = await db.Imoveis.AsNoTracking()
            .SingleOrDefaultAsync(i => i.Id == id && i.ExcluidoEm == null && i.DivulgarSite && i.Situacao == SituacaoImovel.DISPONIVEL, ct);
        if (im is null) return null;
        // locado e à venda: a ficha pública mostra só a venda (o aluguel não está disponível)
        if (await db.ContratosLocacao.AnyAsync(c => c.ImovelId == id && c.Status == StatusContratoLocacao.ATIVO, ct))
        {
            im.Finalidade = FinalidadeImovel.VENDA;
            im.PrecoLocacao = null;
        }
        var carac = await db.ImovelCaracteristicas.AsNoTracking().Where(c => c.ImovelId == id && c.Publico)
            .OrderBy(c => c.Grupo).ThenBy(c => c.Chave).ToListAsync(ct);
        // só fotos: vídeo do Drive não é servido sem login (o vídeo do YouTube do imóvel continua aparecendo)
        var fotos = await db.ImovelMidias.AsNoTracking()
            .Where(m => m.ImovelId == id && m.Publica && m.Tipo == TipoMidia.FOTO && m.ArquivoChave != null && m.ArquivoChave != "")
            .OrderBy(m => m.Ordem).ToListAsync(ct);
        var corretor = im.CorretorResponsavelId is { } cid
            ? await db.Usuarios.Where(x => x.Id == cid).Select(x => x.Nome).FirstOrDefaultAsync(ct)
            : null;
        var quadro = im.EmpreendimentoId is null ? await QuadroEmpreendimento.CarregarAsync(db, im.Id) : null;
        return (new ImovelDetalhe(im, corretor, carac, [.. fotos.Select(m => Detalhar(m, site: true))], [], []), quadro);
    }

    /// <summary>
    /// Fotos da página de temporada: as marcadas para a temporada (capa da temporada primeiro) ou, sem nenhuma marcada,
    /// as públicas de venda (capa primeiro). Mesma ordem da venda.
    /// </summary>
    /// <param name="site">Visitante sem login: endereços públicos (R2 ou site/foto).</param>
    public async Task<IReadOnlyList<MidiaDetalhe>> FotosTemporadaAsync(Guid imovelId, bool site, CancellationToken ct = default)
    {
        await using var db = await fabrica.CreateDbContextAsync(ct);
        var fotos = await db.ImovelMidias.AsNoTracking()
            .Where(m => m.ImovelId == imovelId && (m.Publica || m.Temporada) && m.Tipo == TipoMidia.FOTO && m.ArquivoChave != null && m.ArquivoChave != "")
            .ToListAsync(ct);
        return [.. FotosDaTemporada(fotos).Select(m => Detalhar(m, site))];
    }

    /// <summary>Regra das fotos da temporada sobre as fotos públicas/temporada de um imóvel.</summary>
    internal static IEnumerable<ImovelMidia> FotosDaTemporada(IEnumerable<ImovelMidia> fotos)
    {
        var lista = fotos.ToList();
        return lista.Any(m => m.Temporada)
            ? lista.Where(m => m.Temporada).OrderByDescending(m => m.CapaTemporada).ThenBy(m => m.Ordem)
            : lista.Where(m => m.Publica).OrderByDescending(m => m.Capa).ThenBy(m => m.Ordem);
    }

    /// <summary>
    /// Foto que o site aberto pode entregar sem login: pública, ainda a foto atual da mídia, de imóvel que está no site.
    /// Só confere (sem baixar): a rota usa a versão reduzida em memória e só baixa o original quando ela não existe.
    /// </summary>
    public async Task<bool> FotoNoSiteAsync(Guid midiaId, string arquivo, CancellationToken ct = default)
    {
        await using var db = await fabrica.CreateDbContextAsync(ct);
        // pública (venda) ou escolhida para a temporada
        return await db.ImovelMidias.AsNoTracking().AnyAsync(m => m.Id == midiaId && (m.Publica || m.Temporada) && m.Tipo == TipoMidia.FOTO
            && m.ArquivoChave == arquivo
            && db.Imoveis.Any(i => i.Id == m.ImovelId && i.ExcluidoEm == null && i.DivulgarSite && i.Situacao == SituacaoImovel.DISPONIVEL), ct);
    }

    /// <summary>Original da foto do site no Drive (só depois de <see cref="FotoNoSiteAsync"/>).</summary>
    public Task<ConteudoArquivo?> BaixarFotoNoSiteAsync(string arquivo, CancellationToken ct = default) => armazenamento.BaixarAsync(arquivo, ct);

    public async Task<ImovelDetalhe> DetalheAsync(UsuarioAtual u, Guid id)
    {
        u.Exigir(P.ImoveisVer);
        await using var db = await fabrica.CreateDbContextAsync();
        return await Detalhe(db, u, id);
    }

    private async Task<ImovelDetalhe> Detalhe(InovabensDb db, UsuarioAtual u, Guid id)
    {
        var im = await Acesso.ImovelComAcesso(db, u, id, rastrear: false);
        var carac = await db.ImovelCaracteristicas.AsNoTracking().Where(c => c.ImovelId == id).OrderBy(c => c.Grupo).ThenBy(c => c.Chave).ToListAsync();
        var midias = (await db.ImovelMidias.AsNoTracking().Where(m => m.ImovelId == id).OrderBy(m => m.Ordem).ToListAsync())
            .Where(m => SubpastasDrive.PodeVer(u, m)); // pastas de documentos só com a permissão da pasta
        var props = await db.ImovelProprietarios.AsNoTracking().Where(p => p.ImovelId == id)
            .Select(p => new ProprietarioDetalhe(p.PessoaId, p.Pessoa!.NomeRazao, p.Percentual, p.Principal, p.InicioEm, p.FimEm))
            .ToListAsync();
        var envs = await db.ImovelEnvolvidos.AsNoTracking().Where(e => e.ImovelId == id)
            .Select(e => new EnvolvidoDetalhe(e.PessoaId, e.Pessoa!.NomeRazao, e.Papel,
                db.PerfisPessoa.Where(p => p.Codigo == e.Papel).Select(p => p.Nome).FirstOrDefault() ?? e.Papel, e.Observacao))
            .ToListAsync();
        var corretor = im.CorretorResponsavelId is { } cid
            ? await db.Usuarios.Where(x => x.Id == cid).Select(x => x.Nome).FirstOrDefaultAsync()
            : null;
        return new ImovelDetalhe(im, corretor, carac, [.. midias.Select(Detalhar)], props, envs, pastas.Link(im.DrivePastaId));
    }

    /// <summary>
    /// O id do arquivo vai na URL: muda quando a foto é trocada (Magnific), então o navegador pode guardar em cache.
    /// Fotos publicadas usam as versões WebP do R2 (400 e 1200 px); as demais, a redução feita pelo próprio sistema (?l=).
    /// </summary>
    private MidiaDetalhe Detalhar(ImovelMidia m) => Detalhar(m, site: false);

    /// <param name="site">Site aberto a visitantes: a foto (ainda fora do R2) vem pela rota pública site/foto/..., sem login.</param>
    private MidiaDetalhe Detalhar(ImovelMidia m, bool site)
    {
        var url = string.IsNullOrEmpty(m.ArquivoChave) ? null
            : $"{(site ? "site/foto" : "imoveis/midias")}/{m.Id}/{Uri.EscapeDataString(m.ArquivoChave)}";
        var publica = PublicacaoFotosService.Situacao(m) == SituacaoPublicacao.Publicada ? publicacao.Url(m) : null;
        if (m.Tipo != TipoMidia.FOTO || url is null) return new(m, url, publica);
        return publica is not null
            ? new(m, url, publica, publicacao.Url(m, LarguraMiniatura), publica, m.PublicadaMedia ? publicacao.Url(m, LarguraMedia) : null)
            : new(m, url, null, $"{url}?l={LarguraMiniatura}", $"{url}?l={LarguraTela}", $"{url}?l={LarguraMedia}");
    }

    /// <summary>Larguras que o sistema reduz ao entregar fotos do Drive (400, 800 e 1200 = as mesmas versões publicadas no R2;
    /// 160 = ícone da lista de imóveis no computador, que aparece com 64 px).</summary>
    public const int LarguraIcone = 160, LarguraMiniatura = 400, LarguraMedia = PublicacaoFotosService.LarguraMedia, LarguraTela = 1200;
    public static bool LarguraValida(int largura) => largura is LarguraIcone or LarguraMiniatura or LarguraMedia or LarguraTela;

    /// <param name="codigoExterno">Código que o imóvel já tem fora do sistema (anúncio do Imobibrasil, ex.: CA0060):
    /// usado se estiver no padrão e livre; senão o próximo do prefixo do tipo.</param>
    public async Task<Guid> CriarAsync(UsuarioAtual u, ImovelForm form, string? codigoExterno = null)
    {
        u.Exigir(P.ImoveisCriar);
        Validacao.Validar(form);
        await using var db = await fabrica.CreateDbContextAsync();
        await using var tx = await db.Database.BeginTransactionAsync();

        await ExigirTipoValido(db, form.Tipo, atual: null);
        var externo = codigoExterno?.Trim().ToUpperInvariant();
        var im = new Imovel
        {
            Codigo = await ProximoCodigoAsync(db, form.Tipo) is var proximo && await CodigoLivreAsync(db, externo) ? externo! : proximo,
        };
        form.AplicarEm(im);
        im.Referencia = im.Codigo;
        im.NomeDrive = RegrasImovel.NomeDriveComCodigo(im.Codigo, im.NomeDrive);
        await ExigirNomeDriveLivre(db, im.NomeDrive, exceto: null);
        im.CorretorResponsavelId = Acesso.ResponsavelAoCriar(u, form.CorretorResponsavelId);
        db.Imoveis.Add(im);
        audit.Registrar(db, u.Id, "imoveis", im.Id, "CRIAR", depois: im);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        await TentarCriarPastas(im.Id);
        return im.Id;
    }

    /// <summary>
    /// Cria a pasta do imóvel e as subpastas no Drive. Se o Drive falhar, o cadastro continua valendo: a ficha mostra
    /// o botão "Criar pastas no Drive", e o primeiro envio de arquivo também tenta de novo.
    /// </summary>
    private async Task TentarCriarPastas(Guid id)
    {
        if (!armazenamento.Habilitado) return;
        try { await pastas.GarantirAsync(id); }
        catch (Exception e) { log.LogWarning("Pastas do imóvel {Imovel} não criadas no Drive: {Erro}", id, e.Message); }
    }

    /// <summary>Cria (ou recria) as pastas no Drive pela ficha do imóvel.</summary>
    public async Task CriarPastasDriveAsync(UsuarioAtual u, Guid id)
    {
        u.Exigir(P.ImoveisEditar);
        await using (var db = await fabrica.CreateDbContextAsync())
            await Acesso.ImovelComAcesso(db, u, id, rastrear: false);
        await pastas.GarantirAsync(id);
    }

    /// <summary>Duas pastas com o mesmo nome no Drive confundiriam os arquivos de imóveis diferentes.</summary>
    private static async Task ExigirNomeDriveLivre(InovabensDb db, string? nome, Guid? exceto)
    {
        if (nome is null) return;
        var minusculo = nome.ToLower();
        if (await db.Imoveis.AnyAsync(i => i.ExcluidoEm == null && i.Id != exceto && i.NomeDrive != null && i.NomeDrive.ToLower() == minusculo))
            throw new RegraNegocioException(nameof(ImovelForm.NomeDrive), "Já existe outro imóvel com este nome de pasta no Drive.");
    }

    /// <summary>
    /// Próximo código do prefixo do tipo (CA0109): continua do maior entre o último usado no Imobibrasil
    /// (imoveis_codigo_sequencia) e o maior já gravado no sistema. Precisa estar numa transação: o lock consultivo
    /// evita o mesmo código em cadastros simultâneos.
    /// </summary>
    public static async Task<string> ProximoCodigoAsync(InovabensDb db, string tipo, CancellationToken ct = default)
    {
        await db.Database.ExecuteSqlRawAsync("select pg_advisory_xact_lock(hashtext('imoveis_codigo'))", ct);
        var nome = tipo.Trim();
        var prefixo = await db.TiposImovel.Where(t => t.Nome == nome).Select(t => t.PrefixoCodigo).SingleOrDefaultAsync(ct) ?? "OU";
        var n = await db.Database.SqlQuery<int>($"""
            select greatest(
                coalesce((select ultimo from imoveis_codigo_sequencia where prefixo = {prefixo}), 0),
                coalesce((select max(substring(codigo from 3)::int) from imoveis where codigo ~ ('^' || {prefixo} || '[0-9][0-9][0-9][0-9]$')), 0)
            ) + 1 as "Value"
            """).SingleAsync(ct);
        return RegrasImovel.FormatarCodigo(prefixo, n);
    }

    /// <summary>Código informado de fora (anúncio do Imobibrasil): vale se estiver no padrão e livre.</summary>
    public static async Task<bool> CodigoLivreAsync(InovabensDb db, string? codigo, CancellationToken ct = default) =>
        RegrasImovel.CodigoValido(codigo) && !await db.Imoveis.AnyAsync(i => i.Codigo == codigo, ct);

    /// <summary>Locações em aberto que a venda do imóvel afeta (a tela pede a decisão antes de gravar Vendido).</summary>
    public async Task<Locacao.PendenciasVenda> PendenciasVendaAsync(UsuarioAtual u, Guid id)
    {
        u.Exigir(P.ImoveisVer);
        await using var db = await fabrica.CreateDbContextAsync();
        await Acesso.ImovelComAcesso(db, u, id);
        return await Locacao.VendaComLocacao.PendenciasAsync(db, id);
    }

    public async Task AtualizarAsync(UsuarioAtual u, Guid id, ImovelForm form, Locacao.DecisaoVenda? venda = null)
    {
        u.Exigir(P.ImoveisEditar);
        Validacao.Validar(form);
        await using var db = await fabrica.CreateDbContextAsync();
        var im = await Acesso.ImovelComAcesso(db, u, id);
        await ExigirTipoValido(db, form.Tipo, atual: im.Tipo);
        var antes = im.Copia();
        form.AplicarEm(im);
        EmpreendimentosService.ExigirVendaPermitida(im);
        if (im.Situacao == SituacaoImovel.VENDIDO && antes.Situacao != SituacaoImovel.VENDIDO)
            await Locacao.VendaComLocacao.AplicarAsync(db, audit, u, im, venda);
        // o código não muda na edição (nem trocando o tipo): é o mesmo do site, dos portais, do Drive e dos documentos
        im.Referencia = im.Codigo;
        im.NomeDrive = RegrasImovel.NomeDriveComCodigo(im.Codigo, im.NomeDrive);
        await ExigirNomeDriveLivre(db, im.NomeDrive, exceto: id);
        if (Acesso.NovoResponsavel(u, form.CorretorResponsavelId) is { } r) im.CorretorResponsavelId = r;
        // nome mudou: renomeia a pasta no Drive antes de gravar, para os dois não ficarem diferentes
        if (im.NomeDrive is { } nome && nome != antes.NomeDrive && im.DrivePastaId is { } pasta && armazenamento.Habilitado)
            await pastas.RenomearAsync(pasta, nome);
        audit.Registrar(db, u.Id, "imoveis", id, "ATUALIZAR", antes, im);
        await db.SaveChangesAsync();
        if (im.DrivePastaId is null) await TentarCriarPastas(id);
        else if (SubpastasDrive.ParaLocacao(im.Finalidade) && im.DrivePastaLocacaoId is null) await TentarPastaLocacao(id);
    }

    /// <summary>Imóvel marcado para alugar ganha a "08 - Locação"; se o Drive falhar, a rotina diária tenta de novo.</summary>
    private async Task TentarPastaLocacao(Guid id)
    {
        if (!armazenamento.Habilitado) return;
        try { await pastas.PastaLocacaoAsync(id); }
        catch (Exception e) { log.LogWarning("Pasta de locação do imóvel {Imovel} não criada no Drive: {Erro}", id, e.Message); }
    }

    /// <summary>O tipo precisa estar cadastrado e ativo; um tipo desativado só vale para o imóvel que já o tinha.</summary>
    private static async Task ExigirTipoValido(InovabensDb db, string tipo, string? atual)
    {
        var nome = tipo.Trim();
        if (nome == atual) return;
        if (!await db.TiposImovel.AnyAsync(t => t.Nome == nome && t.Ativo))
            throw new RegraNegocioException(nameof(ImovelForm.Tipo), "Selecione um tipo de imóvel cadastrado.");
    }

    // vão junto com o imóvel (a página exclusiva sai do ar: só abre para imóvel não excluído)
    private static readonly string[] ComposicaoImovel = ["imovel_caracteristicas", "imovel_midias", "paginas_imovel"];

    /// <summary>Tela de confirmação da exclusão: o que vai junto e os vínculos que impedem.</summary>
    public async Task<PreviaExclusao> PreviaExclusaoAsync(UsuarioAtual u, Guid id)
    {
        u.Exigir(P.ImoveisExcluir);
        if (!u.EhAdministrador) throw new AcessoNegadoException();
        await using var db = await fabrica.CreateDbContextAsync();
        var im = await Acesso.ImovelComAcesso(db, u, id, rastrear: false);
        var nome = RegrasImovel.NomeSemCodigo(im.Codigo, im.NomeDrive) ?? im.Titulo;
        return await Vinculos.PreviaAsync(db, "imoveis", id, $"Imóvel {im.Codigo} – {nome}", ComposicaoImovel);
    }

    /// <summary>
    /// Exclusão lógica (excluido_em), confirmada com a senha, só do perfil Administrador e só sem vínculos ativos (proprietários, financeiro,
    /// agenda, CRM…): assim nada fica apontando para um imóvel apagado. Fotos e características vão junto.
    /// </summary>
    public async Task ExcluirAsync(UsuarioAtual u, Guid id, string? senha)
    {
        u.Exigir(P.ImoveisExcluir);
        if (!u.EhAdministrador) throw new AcessoNegadoException();
        await using var db = await fabrica.CreateDbContextAsync();
        var im = await Acesso.ImovelComAcesso(db, u, id);
        await Vinculos.ConfirmarExclusaoAsync(db, u, senha, "imoveis", id, "imóvel", ComposicaoImovel);
        audit.Registrar(db, u.Id, "imoveis", id, "EXCLUIR", antes: im.Copia());
        im.ExcluidoEm = DateTime.UtcNow;
        await db.SaveChangesAsync();
    }

    /* ---------------------- Conjuntos (substituição) ---------------------- */

    public async Task SalvarCaracteristicasAsync(UsuarioAtual u, Guid id, IReadOnlyList<CaracteristicaEntrada> itens)
    {
        u.Exigir(P.ImoveisEditar);
        if (itens.Count > 200) throw new RegraNegocioException("caracteristicas", "Máximo de 200 características.");
        foreach (var it in itens) Validacao.Validar(it);
        // chaves repetidas (sem diferenciar maiúsculas) ficam com a última ocorrência
        var unicos = itens.GroupBy(i => (Texto.Limpo(i.Grupo)?.ToLowerInvariant(), i.Chave.Trim().ToLowerInvariant())).Select(g => g.Last()).ToList();

        await using var db = await fabrica.CreateDbContextAsync();
        await Acesso.ImovelComAcesso(db, u, id, rastrear: false);
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.ImovelCaracteristicas.Where(c => c.ImovelId == id).ExecuteDeleteAsync();
        db.ImovelCaracteristicas.AddRange(unicos.Select(i => new ImovelCaracteristica
        {
            ImovelId = id, Chave = i.Chave.Trim(), Valor = Texto.Limpo(i.Valor), Publico = i.Publico, Grupo = Texto.Limpo(i.Grupo),
        }));
        audit.Registrar(db, u.Id, "imoveis", id, "ATUALIZAR", depois: new { caracteristicas = itens });
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    /// <summary>Regra: a soma dos percentuais VIGENTES (hoje) dos proprietários deve ser 100%.</summary>
    public async Task SalvarProprietariosAsync(UsuarioAtual u, Guid id, IReadOnlyList<ProprietarioEntrada> itens)
    {
        u.Exigir(P.ImoveisEditar);
        if (itens.Count > 50) throw new RegraNegocioException("proprietarios", "Máximo de 50 proprietários.");
        RegrasImovel.ValidarProprietarios(itens, DatasBR.Hoje());

        await using var db = await fabrica.CreateDbContextAsync();
        await Acesso.ImovelComAcesso(db, u, id, rastrear: false);
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.ImovelProprietarios.Where(p => p.ImovelId == id).ExecuteDeleteAsync();
        db.ImovelProprietarios.AddRange(itens.Select(i => new ImovelProprietario
        {
            ImovelId = id, PessoaId = i.PessoaId!.Value, Percentual = i.Percentual!.Value, Principal = i.Principal,
            InicioEm = i.InicioEm, FimEm = i.FimEm,
        }));
        audit.Registrar(db, u.Id, "imoveis", id, "ATUALIZAR", depois: new { proprietarios = itens });
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    public async Task SalvarEnvolvidosAsync(UsuarioAtual u, Guid id, IReadOnlyList<EnvolvidoEntrada> itens)
    {
        u.Exigir(P.ImoveisEditar);
        if (itens.Count > 100) throw new RegraNegocioException("envolvidos", "Máximo de 100 envolvidos.");
        var unicos = itens.DistinctBy(i => (i.PessoaId, i.Papel)).ToList();

        await using var db = await fabrica.CreateDbContextAsync();
        await Acesso.ImovelComAcesso(db, u, id, rastrear: false);
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.ImovelEnvolvidos.Where(e => e.ImovelId == id).ExecuteDeleteAsync();
        db.ImovelEnvolvidos.AddRange(unicos.Select(i => new ImovelEnvolvido
        {
            ImovelId = id, PessoaId = i.PessoaId, Papel = i.Papel, Observacao = Texto.Limpo(i.Observacao),
        }));
        audit.Registrar(db, u.Id, "imoveis", id, "ATUALIZAR", depois: new { envolvidos = itens });
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    /* ------------------------------- Mídias ------------------------------- */

    public bool ArmazenamentoHabilitado => armazenamento.Habilitado;
    public bool PublicacaoHabilitada => publicacao.Habilitada;

    /// <summary>
    /// Grava o arquivo na subpasta escolhida da pasta do imóvel no Drive. Só imagens e vídeos em "04 - Fotos e Vídeos"
    /// entram na galeria (capa, limite de fotos, site); o resto é documento.
    /// </summary>
    /// <param name="publica">Só vale para fotos e vídeos em "04": foto pública ganha cópia no R2 (site e portais).</param>
    public async Task EnviarMidiaAsync(UsuarioAtual u, Guid id, Stream conteudo, string nomeOriginal, string contentType,
        int subpasta, bool publica = false, string? legenda = null, CancellationToken ct = default, bool melhorar = true)
    {
        u.Exigir(P.ImoveisEditar);
        await using var db = await fabrica.CreateDbContextAsync();
        await Acesso.ImovelComAcesso(db, u, id, rastrear: false);
        if (!armazenamento.Habilitado)
            throw new ServicoIndisponivelException("Google Drive não configurado (GOOGLE_DRIVE_ID e GOOGLE_DRIVE_CREDENCIAIS).");
        SubpastasDrive.Nome(subpasta); // valida
        if (!SubpastasDrive.PodeVer(u, subpasta)) throw new AcessoNegadoException();

        var tipo = SubpastasDrive.TipoNaPasta(subpasta, RegrasImovel.ArquivoSeguro(nomeOriginal, contentType).Tipo);
        if (tipo == TipoMidia.FOTO && await db.ImovelMidias.CountAsync(m => m.ImovelId == id && m.Tipo == TipoMidia.FOTO, ct) >= RegrasImovel.MaximoFotos)
            throw new RegraNegocioException("arquivo", $"Limite de {RegrasImovel.MaximoFotos} fotos por imóvel atingido. Exclua uma foto para enviar outra.");
        var nome = Path.GetFileName(nomeOriginal.Trim());
        if (nome.Length == 0) nome = "arquivo";
        if (nome.Length > 255) nome = nome[..255];

        // no Drive o arquivo fica com o tipo informado (para abrir certo lá); ao servir pelo sistema, ArquivoSeguro filtra
        var pasta = await pastas.SubpastaAsync(id, subpasta, ct);
        var chave = await PastasDriveService.Chamar(() => armazenamento.EnviarAsync(pasta, nome, conteudo, RegrasImovel.TipoInformado(contentType), ct));

        var proximaOrdem = (await db.ImovelMidias.Where(m => m.ImovelId == id).MaxAsync(m => (int?)m.Ordem, ct) ?? -1) + 1;
        var temFoto = await db.ImovelMidias.AnyAsync(m => m.ImovelId == id && m.Tipo == TipoMidia.FOTO, ct);
        db.ImovelMidias.Add(new ImovelMidia
        {
            ImovelId = id, Tipo = tipo, ArquivoChave = chave, Subpasta = (short)subpasta,
            NomeOriginal = nome,
            Legenda = Texto.Limpo(legenda), Ordem = proximaOrdem,
            Capa = tipo == TipoMidia.FOTO && !temFoto, // a primeira foto vira capa
            Publica = publica && tipo is TipoMidia.FOTO or TipoMidia.VIDEO, // documentos nunca vão para o site
            // com o Magnific configurado, a foto é melhorada em segundo plano (MelhoriaFotosService)
            // melhorar: false na importação em lote (cada foto melhorada gasta créditos do Magnific)
            MelhoriaStatus = melhorar && MelhoriaAutomatica(tipo, RegrasImovel.TipoInformado(contentType)) ? StatusMelhoria.PENDENTE : null,
            MelhoriaAtualizadaEm = DateTime.UtcNow,
        });
        await db.SaveChangesAsync(ct);
    }

    public bool MelhoriaHabilitada => magnific.Configurado && armazenamento.Habilitado;

    private bool MelhoriaAutomatica(TipoMidia tipo, string contentType) =>
        MelhoriaHabilitada && tipo == TipoMidia.FOTO && ImagemFoto.Suportado(contentType);

    /// <summary>Só as mídias do imóvel (a tela recarrega enquanto há fotos sendo melhoradas).</summary>
    public async Task<IReadOnlyList<MidiaDetalhe>> MidiasAsync(UsuarioAtual u, Guid id)
    {
        u.Exigir(P.ImoveisVer);
        await using var db = await fabrica.CreateDbContextAsync();
        await Acesso.ImovelComAcesso(db, u, id, rastrear: false);
        var midias = await db.ImovelMidias.AsNoTracking().Where(m => m.ImovelId == id).OrderBy(m => m.Ordem).ToListAsync();
        return [.. midias.Where(m => SubpastasDrive.PodeVer(u, m)).Select(Detalhar)];
    }

    /// <summary>Só confere se o usuário pode abrir o arquivo da mídia (sem baixar do Drive); usado com a foto reduzida em cache.</summary>
    public async Task ConferirArquivoMidiaAsync(UsuarioAtual u, Guid midiaId, string arquivoId, CancellationToken ct = default)
    {
        u.Exigir(P.ImoveisVer);
        await using var db = await fabrica.CreateDbContextAsync(ct);
        var m = await db.ImovelMidias.AsNoTracking().SingleOrDefaultAsync(x => x.Id == midiaId, ct)
            ?? throw new NaoEncontradoException("Arquivo não encontrado.");
        await Acesso.ImovelComAcesso(db, u, m.ImovelId, rastrear: false);
        if (arquivoId != m.ArquivoChave && arquivoId != m.ArquivoOriginalChave || !SubpastasDrive.PodeVer(u, m))
            throw new NaoEncontradoException("Arquivo não encontrado.");
    }

    /// <summary>
    /// Arquivo para o navegador (o Drive é privado; o sistema confere o acesso e repassa). <paramref name="arquivoId"/>
    /// tem de ser o arquivo atual da mídia ou o original guardado pela melhoria.
    /// </summary>
    public async Task<ArquivoMidia> ArquivoMidiaAsync(UsuarioAtual u, Guid midiaId, string arquivoId, CancellationToken ct = default)
    {
        u.Exigir(P.ImoveisVer);
        await using var db = await fabrica.CreateDbContextAsync(ct);
        var m = await db.ImovelMidias.AsNoTracking().SingleOrDefaultAsync(x => x.Id == midiaId, ct)
            ?? throw new NaoEncontradoException("Arquivo não encontrado.");
        await Acesso.ImovelComAcesso(db, u, m.ImovelId, rastrear: false);
        if (arquivoId != m.ArquivoChave && arquivoId != m.ArquivoOriginalChave || !SubpastasDrive.PodeVer(u, m))
            throw new NaoEncontradoException("Arquivo não encontrado.");
        var conteudo = await armazenamento.BaixarAsync(arquivoId, ct) ?? throw new NaoEncontradoException("Arquivo não encontrado no Google Drive.");
        // só imagem, vídeo e PDF abrem no navegador; o resto (HTML, SVG...) é sempre baixado
        var seguro = RegrasImovel.ArquivoSeguro(m.NomeOriginal ?? "arquivo", conteudo.Tipo);
        return new ArquivoMidia(conteudo.Dados, seguro.ContentType, m.NomeOriginal ?? "arquivo", seguro.Download);
    }

    public async Task AtualizarMidiaAsync(UsuarioAtual u, Guid midiaId, MidiaAlteracao b)
    {
        u.Exigir(P.ImoveisEditar);
        Validacao.Validar(b);
        await using var db = await fabrica.CreateDbContextAsync();
        var m = await MidiaComAcesso(db, u, midiaId);
        await using var tx = await db.Database.BeginTransactionAsync();
        if (b.Capa == true)
            await db.ImovelMidias.Where(x => x.ImovelId == m.ImovelId && x.Id != m.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Capa, false));
        if (b.Legenda is not null) m.Legenda = Texto.Limpo(b.Legenda);
        if (b.Ordem is { } o) m.Ordem = Math.Max(0, o);
        if (b.Capa is { } capa) m.Capa = capa;
        if (b.CapaTemporada == true)
            await db.ImovelMidias.Where(x => x.ImovelId == m.ImovelId && x.Id != m.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.CapaTemporada, false));
        if ((b.Temporada == true || b.CapaTemporada == true) && m.Tipo != TipoMidia.FOTO)
            throw new RegraNegocioException("temporada", "Só fotos entram na temporada.");
        var antesVisivel = m.Publica || m.Temporada;
        if (b.Temporada is { } tem)
        {
            m.Temporada = tem;
            if (!tem) m.CapaTemporada = false;     // saiu da temporada: deixa de ser a capa dela
        }
        if (b.CapaTemporada is { } ct)
        {
            m.CapaTemporada = ct;
            if (ct) m.Temporada = true;            // capa da temporada está sempre nas fotos dela
        }
        // passou a aparecer só pela temporada: tenta publicar no R2 (a rotina publica ou retira)
        if (!antesVisivel && m.Temporada && m.PublicaChave is null) { m.PublicadaArquivo = null; m.PublicacaoErro = null; }
        if (b.Publica is { } pub && pub != m.Publica)
        {
            if (pub && m.Tipo is not (TipoMidia.FOTO or TipoMidia.VIDEO))
                throw new RegraNegocioException("publica", "Só fotos e vídeos podem ser públicos.");
            m.Publica = pub;
            // marcada de novo: tenta publicar outra vez, mesmo que tenha falhado antes (a rotina publica ou retira)
            if (m.PublicaChave is null) m.PublicadaArquivo = null;
            m.PublicacaoErro = null;
        }
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    public async Task RemoverMidiaAsync(UsuarioAtual u, Guid midiaId)
    {
        u.Exigir(P.ImoveisEditar);
        await using var db = await fabrica.CreateDbContextAsync();
        var m = await MidiaComAcesso(db, u, midiaId);
        db.ImovelMidias.Remove(m);
        await db.SaveChangesAsync();
        await armazenamento.RemoverAsync(m.ArquivoChave);
        if (m.ArquivoOriginalChave is { } original) await armazenamento.RemoverAsync(original);
        await publicacao.RemoverCopiaAsync(m.PublicaChave);
    }

    private static async Task<ImovelMidia> MidiaComAcesso(InovabensDb db, UsuarioAtual u, Guid midiaId)
    {
        var m = await db.ImovelMidias.SingleOrDefaultAsync(x => x.Id == midiaId)
            ?? throw new NaoEncontradoException("Mídia não encontrada.");
        await Acesso.ImovelComAcesso(db, u, m.ImovelId, rastrear: false);
        if (!SubpastasDrive.PodeVer(u, m)) throw new NaoEncontradoException("Mídia não encontrada.");
        return m;
    }

    /* --------------------------- Regularizações --------------------------- */

    public async Task<IReadOnlyList<RegularizacaoDetalhe>> ListarRegularizacoesAsync(UsuarioAtual u, Guid imovelId)
    {
        u.Exigir(P.ImoveisVer);
        await using var db = await fabrica.CreateDbContextAsync();
        await Acesso.ImovelComAcesso(db, u, imovelId, rastrear: false);
        return await db.Regularizacoes.AsNoTracking()
            .Where(r => r.ImovelId == imovelId && r.ExcluidoEm == null)
            .OrderByDescending(r => r.CriadoEm)
            .Select(r => new RegularizacaoDetalhe(r, r.Profissional != null ? r.Profissional.NomeRazao : null))
            .ToListAsync();
    }

    public async Task CriarRegularizacaoAsync(UsuarioAtual u, Guid imovelId, RegularizacaoForm form)
    {
        u.Exigir(P.ImoveisEditar);
        Validacao.Validar(form);
        await using var db = await fabrica.CreateDbContextAsync();
        await Acesso.ImovelComAcesso(db, u, imovelId, rastrear: false);
        var r = new Regularizacao { ImovelId = imovelId };
        await ExigirTipoRegularizacao(db, form.Tipo, atual: null);
        form.AplicarEm(r);
        db.Regularizacoes.Add(r);
        audit.Registrar(db, u.Id, "regularizacoes", r.Id, "CRIAR", depois: r);
        await db.SaveChangesAsync();
    }

    public async Task AtualizarRegularizacaoAsync(UsuarioAtual u, Guid regId, RegularizacaoForm form)
    {
        u.Exigir(P.ImoveisEditar);
        Validacao.Validar(form);
        await using var db = await fabrica.CreateDbContextAsync();
        var r = await RegComAcesso(db, u, regId);
        var antes = r.Copia();
        await ExigirTipoRegularizacao(db, form.Tipo, atual: r.Tipo);
        form.AplicarEm(r);
        audit.Registrar(db, u.Id, "regularizacoes", regId, "ATUALIZAR", antes, r);
        await db.SaveChangesAsync();
    }

    public async Task ExcluirRegularizacaoAsync(UsuarioAtual u, Guid regId)
    {
        u.Exigir(P.ImoveisEditar);
        await using var db = await fabrica.CreateDbContextAsync();
        var r = await RegComAcesso(db, u, regId);
        audit.Registrar(db, u.Id, "regularizacoes", regId, "EXCLUIR", antes: r.Copia());
        r.ExcluidoEm = DateTime.UtcNow;
        await db.SaveChangesAsync();
    }

    /// <summary>O tipo tem de estar no cadastro e ativo (o que a regularização já tinha pode ser mantido mesmo desativado).</summary>
    private static async Task ExigirTipoRegularizacao(InovabensDb db, string tipo, string? atual)
    {
        if (tipo == atual) return;
        if (!await db.TiposRegularizacao.AnyAsync(t => t.Nome == tipo && t.Ativo))
            throw new RegraNegocioException(nameof(RegularizacaoForm.Tipo), "Tipo de regularização não cadastrado ou inativo.");
    }

    private static async Task<Regularizacao> RegComAcesso(InovabensDb db, UsuarioAtual u, Guid regId)
    {
        var r = await db.Regularizacoes.SingleOrDefaultAsync(x => x.Id == regId && x.ExcluidoEm == null)
            ?? throw new NaoEncontradoException("Regularização não encontrada.");
        await Acesso.ImovelComAcesso(db, u, r.ImovelId, rastrear: false);
        return r;
    }
}
