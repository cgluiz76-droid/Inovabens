using Inovabens.Core.Comum;
using Inovabens.Core.Dados;
using Microsoft.EntityFrameworkCore;

namespace Inovabens.Core.Servicos;

/// <summary>Listas para caixas de seleção (corretores, pessoas).</summary>
public sealed class OpcoesService(IDbContextFactory<InovabensDb> fabrica)
{
    public async Task<IReadOnlyList<Opcao>> CorretoresAsync()
    {
        await using var db = await fabrica.CreateDbContextAsync();
        return await db.Usuarios.AsNoTracking()
            .Where(u => u.Ativo && u.ExcluidoEm == null)
            .OrderBy(u => u.Nome)
            .Select(u => new Opcao(u.Id, u.Nome))
            .ToListAsync();
    }

    /// <summary>Pessoas cadastradas (exige pessoas:ver; sem a permissão a lista vem vazia, como na versão Node).</summary>
    public async Task<IReadOnlyList<Opcao>> PessoasAsync(UsuarioAtual u, int limite = 500)
    {
        if (!u.Pode(Dominio.Permissoes.PessoasVer)) return [];
        await using var db = await fabrica.CreateDbContextAsync();
        return await db.Pessoas.AsNoTracking()
            .Where(p => p.ExcluidoEm == null)
            .OrderBy(p => p.NomeRazao)
            .Take(limite)
            .Select(p => new Opcao(p.Id, p.NomeRazao))
            .ToListAsync();
    }

    /// <summary>Imóveis visíveis ao usuário (corretor: só os seus), rotulados "código · título".</summary>
    public async Task<IReadOnlyList<Opcao>> ImoveisAsync(UsuarioAtual u)
    {
        if (!u.Pode(Dominio.Permissoes.ImoveisVer)) return [];
        await using var db = await fabrica.CreateDbContextAsync();
        var q = db.Imoveis.AsNoTracking().Where(i => i.ExcluidoEm == null).VisiveisPara(u);
        return await q.OrderBy(i => i.Codigo)
            .Select(i => new Opcao(i.Id, i.Codigo + " · " + i.Titulo))
            .ToListAsync();
    }

    /// <summary>
    /// Imóveis que podem receber um contrato de locação: finalidade locação (ou ambos), situação "Disponível" e sem outro
    /// contrato ativo ou em rascunho. <paramref name="incluir"/> entra sempre (o imóvel do contrato que está sendo editado,
    /// ou o que veio da proposta/ficha do imóvel).
    /// </summary>
    public async Task<IReadOnlyList<Opcao>> ImoveisParaLocacaoAsync(UsuarioAtual u, Guid? incluir = null)
    {
        if (!u.Pode(Dominio.Permissoes.ImoveisVer)) return [];
        await using var db = await fabrica.CreateDbContextAsync();
        var ocupados = db.ContratosLocacao
            .Where(c => c.Status == Dominio.StatusContratoLocacao.ATIVO || c.Status == Dominio.StatusContratoLocacao.RASCUNHO)
            .Select(c => c.ImovelId);
        var lista = await db.Imoveis.AsNoTracking().Where(i => i.ExcluidoEm == null).VisiveisPara(u)
            .Where(i => i.Id == incluir
                || (i.Finalidade != Dominio.FinalidadeImovel.VENDA && i.Situacao == Dominio.SituacaoImovel.DISPONIVEL && !ocupados.Contains(i.Id)))
            .OrderBy(i => i.Codigo)
            .Select(i => new { i.Id, i.Codigo, i.NomeDrive, i.Titulo })
            .ToListAsync();
        // locação mostra o "Nome do Imóvel" (o mesmo da lista de imóveis)
        return [.. lista.Select(i => new Opcao(i.Id, i.Codigo + " · " + Imoveis.RegrasImovel.NomeExibicao(i.NomeDrive, i.Titulo)))];
    }

    /// <summary>
    /// Imóveis que podem entrar em temporada: disponíveis e sem contrato de locação, inclusive os só à venda
    /// (aluga por dias enquanto não vende; a finalidade continua Venda e não aparece como aluguel no site/portais).
    /// </summary>
    public async Task<IReadOnlyList<Opcao>> ImoveisParaTemporadaAsync(UsuarioAtual u)
    {
        if (!u.Pode(Dominio.Permissoes.ImoveisVer)) return [];
        await using var db = await fabrica.CreateDbContextAsync();
        var ocupados = db.ContratosLocacao
            .Where(c => c.Status == Dominio.StatusContratoLocacao.ATIVO || c.Status == Dominio.StatusContratoLocacao.RASCUNHO)
            .Select(c => c.ImovelId);
        var lista = await db.Imoveis.AsNoTracking().Where(i => i.ExcluidoEm == null).VisiveisPara(u)
            .Where(i => i.Situacao == Dominio.SituacaoImovel.DISPONIVEL && !ocupados.Contains(i.Id))
            .OrderBy(i => i.Codigo)
            .Select(i => new { i.Id, i.Codigo, i.NomeDrive, i.Titulo })
            .ToListAsync();
        // locação mostra o "Nome do Imóvel" (o mesmo da lista de imóveis)
        return [.. lista.Select(i => new Opcao(i.Id, i.Codigo + " · " + Imoveis.RegrasImovel.NomeExibicao(i.NomeDrive, i.Titulo)))];
    }

    /// <summary>Imóveis visíveis ao usuário com a situação, para filtrar por situação na própria tela (Agenda).</summary>
    public async Task<IReadOnlyList<OpcaoImovel>> ImoveisComSituacaoAsync(UsuarioAtual u)
    {
        if (!u.Pode(Dominio.Permissoes.ImoveisVer)) return [];
        await using var db = await fabrica.CreateDbContextAsync();
        return await db.Imoveis.AsNoTracking().Where(i => i.ExcluidoEm == null).VisiveisPara(u)
            .OrderBy(i => i.Codigo)
            .Select(i => new OpcaoImovel(i.Id, i.Codigo + " · " + i.Titulo, i.Situacao))
            .ToListAsync();
    }

    /// <summary>Imóveis que podem virar interesse de um lead: os visíveis, menos vendidos e arquivados.</summary>
    public async Task<IReadOnlyList<Opcao>> ImoveisParaInteresseAsync(UsuarioAtual u)
    {
        if (!u.Pode(Dominio.Permissoes.ImoveisVer)) return [];
        await using var db = await fabrica.CreateDbContextAsync();
        var fora = Crm.CrmService.SituacoesSemInteresse;
        return await db.Imoveis.AsNoTracking().Where(i => i.ExcluidoEm == null && !fora.Contains(i.Situacao)).VisiveisPara(u)
            .OrderBy(i => i.Codigo)
            .Select(i => new Opcao(i.Id, i.Codigo + " · " + i.Titulo))
            .ToListAsync();
    }
}

/// <summary>Imóvel numa lista de escolha, com a situação (permite filtrar sem ir de novo ao banco).</summary>
public sealed record OpcaoImovel(Guid Id, string Nome, Dominio.SituacaoImovel Situacao)
{
    /// <summary>
    /// Ativo = fora de Vendido e Arquivado (mesma regra dos imóveis de interesse do CRM). As listas de escolha mostram
    /// só os ativos por padrão; um filtro mostra os demais.
    /// </summary>
    public bool Ativo => !Crm.CrmService.SituacoesSemInteresse.Contains(Situacao);

    /// <summary>Nome com a situação quando inativo, para o usuário entender por que estava escondido.</summary>
    public string NomeComSituacao => Ativo ? Nome : $"{Nome} ({Texto.Rotulo(Situacao)})";
}
