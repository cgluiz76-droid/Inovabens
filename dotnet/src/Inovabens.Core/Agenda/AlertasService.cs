using Inovabens.Core.Comum;
using Inovabens.Core.Dados;
using Inovabens.Core.Dominio;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace Inovabens.Core.Agenda;

public sealed record AlertaItem(Alerta Dados, Guid? CompromissoId, string? CompromissoTitulo, Guid? ImovelId, Guid? LeadId = null, Funil? FunilProcesso = null,
    Guid? ContratoLocacaoId = null);

public sealed record ResultadoVerificacao(int Criados, int Resolvidos);

/// <summary>Alertas do usuário e as verificações periódicas (port de alertas.module.ts).</summary>
public sealed class AlertasService(IDbContextFactory<InovabensDb> fabrica)
{
    public async Task<IReadOnlyList<AlertaItem>> ListarAsync(UsuarioAtual u, bool incluirResolvidos)
    {
        await using var db = await fabrica.CreateDbContextAsync();
        var q = db.Alertas.AsNoTracking().Where(a => a.UsuarioId == u.Id);
        if (!incluirResolvidos) q = q.Where(a => a.ResolvidoEm == null);
        return await (
            from a in q
            join c in db.Compromissos on a.CompromissoId equals c.Id into cs
            from c in cs.DefaultIfEmpty()
            join l in db.LancamentosFinanceiros on a.LancamentoId equals l.Id into ls
            from l in ls.DefaultIfEmpty()
            join p in db.Processos on a.ProcessoId equals p.Id into ps
            from p in ps.DefaultIfEmpty()
            join av in db.LocacaoAvisos on a.LocacaoAvisoId equals av.Id into avs
            from av in avs.DefaultIfEmpty()
            orderby a.GeradoEm descending
            select new AlertaItem(a, c == null ? null : c.Id, c == null ? null : c.Titulo,
                c != null ? c.ImovelId : l != null ? l.ImovelId : p != null ? p.ImovelId : null, a.LeadId,
                p == null ? null : p.Funil, av == null ? null : av.ContratoId)
        ).Take(200).ToListAsync();
    }

    public async Task<int> ContagemAsync(UsuarioAtual u)
    {
        await using var db = await fabrica.CreateDbContextAsync();
        return await db.Alertas.CountAsync(a => a.UsuarioId == u.Id && a.ResolvidoEm == null);
    }

    public async Task MarcarLidoAsync(UsuarioAtual u, Guid id)
    {
        await using var db = await fabrica.CreateDbContextAsync();
        var n = await db.Alertas.Where(a => a.Id == id && a.UsuarioId == u.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.LidoEm, DateTime.UtcNow));
        if (n == 0) throw new NaoEncontradoException("Alerta não encontrado.");
    }

    /// <summary>Compromisso concluído, cancelado, excluído ou reagendado para o futuro encerra o alerta de "não cumprido".</summary>
    internal static Task ResolverDoCompromisso(InovabensDb db, Guid compromissoId) =>
        db.Alertas.Where(a => a.CompromissoId == compromissoId && a.ResolvidoEm == null)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.ResolvidoEm, DateTime.UtcNow));

    /// <summary>
    /// REGRA: compromisso PENDENTE cujo fim já passou gera 1 alerta aberto para o responsável (idempotente:
    /// índice único parcial). Resolve os alertas de compromissos que deixaram de estar vencidos.
    /// </summary>
    public async Task<ResultadoVerificacao> VerificarCompromissosAsync(CancellationToken ct = default)
    {
        await using var db = await fabrica.CreateDbContextAsync(ct);
        var criados = await db.Database.ExecuteSqlRawAsync("""
            insert into alertas (tipo, usuario_id, compromisso_id, mensagem)
            select 'COMPROMISSO_NAO_CUMPRIDO'::tipo_alerta, c.responsavel_id, c.id,
                   'Compromisso não cumprido: ' || c.titulo || ' (' || i.codigo || ') — terminou em '
                   || to_char(c.fim_em at time zone 'America/Sao_Paulo', 'DD/MM/YYYY HH24:MI')
              from compromissos c join imoveis i on i.id = c.imovel_id
             where c.status = 'PENDENTE' and c.fim_em < now() and c.excluido_em is null
            on conflict do nothing
            """, ct);
        var resolvidos = await db.Database.ExecuteSqlRawAsync("""
            update alertas a set resolvido_em = now()
             where a.resolvido_em is null and a.tipo = 'COMPROMISSO_NAO_CUMPRIDO'
               and exists (select 1 from compromissos c where c.id = a.compromisso_id
                            and (c.status <> 'PENDENTE' or c.fim_em >= now() or c.excluido_em is not null))
            """, ct);
        return new ResultadoVerificacao(criados, resolvidos);
    }

    /// <summary>
    /// Títulos a pagar/receber em atraso (abertos ou previstos com vencimento passado) alertam cada usuário com financeiro:ver
    /// (Administrador e Financeiro). Liquidar, ignorar ou excluir o título resolve o alerta.
    /// </summary>
    public async Task<ResultadoVerificacao> VerificarAtrasadosAsync(CancellationToken ct = default)
    {
        await using var db = await fabrica.CreateDbContextAsync(ct);
        var criados = await db.Database.ExecuteSqlRawAsync("""
            insert into alertas (tipo, usuario_id, lancamento_id, mensagem)
            select 'TITULO_EM_ATRASO'::tipo_alerta, u.id, l.id,
                   (case when l.valor < 0 then 'A pagar' else 'A receber' end) || ' em atraso desde ' || to_char(l.data, 'DD/MM/YYYY') || ': '
                   || coalesce(i.codigo || '-' || lpad(l.numero::text, 4, '0'), i.codigo) || ' ' || l.descricao
                   || (case when l.situacao = 'PREVISTO' then ' (previsto, a confirmar)' else '' end)
              from lancamentos_financeiros l
              join imoveis i on i.id = l.imovel_id
              cross join (select distinct u2.id, pf.escopo_proprio from usuarios u2
                            join perfis pf on pf.id = u2.perfil_id
                            join perfil_permissoes pp on pp.perfil_id = u2.perfil_id join permissoes m on m.id = pp.permissao_id
                           where m.codigo = 'financeiro:ver' and u2.ativo and u2.excluido_em is null) u
             where l.situacao in ('ABERTO', 'PREVISTO') and l.data < @hoje
               -- perfil com escopo próprio só é avisado dos imóveis da sua carteira (como na lista de atrasados)
               and (not u.escopo_proprio or i.corretor_responsavel_id = u.id)
               and l.excluido_em is null and i.excluido_em is null
            on conflict do nothing
            """, [new NpgsqlParameter("hoje", NpgsqlDbType.Date) { Value = DatasBR.Hoje() }], ct);
        var resolvidos = await db.Database.ExecuteSqlRawAsync("""
            update alertas a set resolvido_em = now()
             where a.resolvido_em is null and a.tipo = 'TITULO_EM_ATRASO'
               and exists (select 1 from lancamentos_financeiros l
                            where l.id = a.lancamento_id and (l.situacao in ('LIQUIDADO', 'IGNORADO') or l.excluido_em is not null))
            """, ct);
        return new ResultadoVerificacao(criados, resolvidos);
    }

    /// <summary>
    /// REGRA: bucket público (Cloudflare R2) com <paramref name="bytes"/> acima de <paramref name="limiteGb"/> gera um alerta
    /// aberto para cada usuário com admin:config (o texto é atualizado a cada medição); abaixo do limite, os abertos se resolvem.
    /// </summary>
    public async Task<ResultadoVerificacao> VerificarLimiteGratuitoAsync(long bytes, decimal limiteGb, CancellationToken ct = default)
    {
        await using var db = await fabrica.CreateDbContextAsync(ct);
        var abertos = db.Alertas.Where(a => a.Tipo == TipoAlerta.LIMITE_GRATUITO && a.ResolvidoEm == null);
        if (bytes < (long)(limiteGb * 1024 * 1024 * 1024))
            return new ResultadoVerificacao(0, await abertos.ExecuteUpdateAsync(x => x.SetProperty(a => a.ResolvidoEm, DateTime.UtcNow), ct));

        var mensagem = $"Fotos públicas no Cloudflare R2: {Servicos.R2ArmazenamentoPublico.DescreverUso(bytes)}, acima do aviso de " +
                       $"{limiteGb.ToString("0.##", System.Globalization.CultureInfo.GetCultureInfo("pt-BR"))} GB. " +
                       $"Acima de {Servicos.R2ArmazenamentoPublico.GratuitoGb} GB a Cloudflare cobra cerca de US$ 0,015 por GB por mês.";
        await abertos.ExecuteUpdateAsync(x => x.SetProperty(a => a.Mensagem, mensagem), ct);
        var jaAvisados = abertos.Select(a => a.UsuarioId);
        var destinatarios = await db.Usuarios
            .Where(u => u.Ativo && u.ExcluidoEm == null && !jaAvisados.Contains(u.Id))
            .Where(u => db.PerfilPermissoes.Any(pp => pp.PerfilId == u.PerfilId && pp.Permissao!.Codigo == Permissoes.AdminConfig))
            .Select(u => u.Id).ToListAsync(ct);
        foreach (var id in destinatarios)
            db.Alertas.Add(new Alerta { Id = Guid.NewGuid(), Tipo = TipoAlerta.LIMITE_GRATUITO, UsuarioId = id, Mensagem = mensagem });
        await db.SaveChangesAsync(ct);
        return new ResultadoVerificacao(destinatarios.Count, 0);
    }
}
