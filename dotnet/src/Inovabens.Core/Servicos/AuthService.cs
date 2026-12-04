using Inovabens.Core.Comum;
using Inovabens.Core.Dados;
using Inovabens.Core.Dominio;
using Microsoft.EntityFrameworkCore;
using OtpNet;

namespace Inovabens.Core.Servicos;

public enum SituacaoLogin { Sucesso, Falha, PedeTotp }

/// <param name="ContaBloqueada">Só para uso interno (testes, diagnóstico): a tela mostra a mesma mensagem de credencial inválida.</param>
public sealed record ResultadoLogin(SituacaoLogin Situacao, UsuarioAtual? Usuario = null, string? Mensagem = null, bool ContaBloqueada = false);

public sealed record ConfiguracaoTotp(string Segredo, string OtpauthUrl);

public sealed class AlterarSenhaForm
{
    [System.ComponentModel.DataAnnotations.Required(ErrorMessage = "Informe a senha atual.")]
    public string SenhaAtual { get; set; } = "";

    [System.ComponentModel.DataAnnotations.Required(ErrorMessage = "Informe a nova senha."), SenhaForte]
    public string NovaSenha { get; set; } = "";
}

/// <summary>
/// Login contra a tabela <c>usuarios</c> existente. As senhas foram gravadas pelo Node com Argon2id
/// no formato PHC ($argon2id$v=19$...), que é verificado aqui sem precisar recriar senhas.
/// </summary>
public sealed class AuthService(IDbContextFactory<InovabensDb> fabrica, AuditService audit, InovabensOpcoes op)
{
    private const int MaxFalhas = 5;
    // evita revelar (por tempo de resposta) se o e-mail existe
    private static readonly Lazy<string> HashFicticio = new(() => Senhas.Hash("dummy-password"));

    public async Task<ResultadoLogin> LoginAsync(string email, string senha, string? totp)
    {
        await using var db = await fabrica.CreateDbContextAsync();
        var e = email.Trim().ToLowerInvariant();
        var u = await db.Usuarios.Include(x => x.Perfil)
            .SingleOrDefaultAsync(x => x.Email.ToLower() == e && x.ExcluidoEm == null);

        if (u is null)
        {
            SenhaConfere(HashFicticio.Value, senha);
            return Falha("Credenciais inválidas.");
        }
        if (u.BloqueadoAte > DateTime.UtcNow)
        {
            // mesma resposta e mesmo custo de uma senha errada: a mensagem de bloqueio revelaria que o e-mail tem conta
            SenhaConfere(u.SenhaHash, senha);
            return Falha("Credenciais inválidas.") with { ContaBloqueada = true };
        }

        if (!SenhaConfere(u.SenhaHash, senha) || !u.Ativo)
        {
            if (u.Ativo) await RegistrarFalha(db, u);
            return Falha("Credenciais inválidas.");
        }
        if (u.TotpAtivo)
        {
            if (string.IsNullOrWhiteSpace(totp)) return new ResultadoLogin(SituacaoLogin.PedeTotp, Mensagem: "Informe o código do aplicativo autenticador.");
            if (!await CodigoTotpAceito(db, u, totp))
            {
                await RegistrarFalha(db, u);
                return Falha("Código de verificação inválido.");
            }
        }

        u.TentativasFalhas = 0;
        u.BloqueadoAte = null;
        u.UltimoLoginEm = DateTime.UtcNow;
        audit.Registrar(db, u.Id, "usuarios", u.Id, "LOGIN");
        await db.SaveChangesAsync();
        return new ResultadoLogin(SituacaoLogin.Sucesso, await Montar(db, u));
    }

    /// <summary>Relê usuário/perfil/permissões (usado para revalidar o cookie periodicamente). null = acesso revogado.</summary>
    public async Task<UsuarioAtual?> RecarregarAsync(Guid usuarioId)
    {
        await using var db = await fabrica.CreateDbContextAsync();
        var u = await db.Usuarios.AsNoTracking().Include(x => x.Perfil)
            .SingleOrDefaultAsync(x => x.Id == usuarioId && x.ExcluidoEm == null && x.Ativo);
        return u is null ? null : await Montar(db, u);
    }

    /// <summary>Usuário ativo com perfil e permissões atuais, para tarefas em segundo plano feitas em nome dele. null = inativo ou excluído.</summary>
    internal static async Task<UsuarioAtual?> CarregarAsync(InovabensDb db, Guid usuarioId, CancellationToken ct = default)
    {
        var u = await db.Usuarios.AsNoTracking().Include(x => x.Perfil)
            .SingleOrDefaultAsync(x => x.Id == usuarioId && x.ExcluidoEm == null && x.Ativo, ct);
        return u is null ? null : await Montar(db, u);
    }

    private static async Task<UsuarioAtual> Montar(InovabensDb db, Usuario u)
    {
        var perms = await db.PerfilPermissoes.Where(pp => pp.PerfilId == u.PerfilId)
            .Select(pp => pp.Permissao!.Codigo).ToListAsync();
        return new UsuarioAtual(u.Id, u.Nome, u.Email, u.PerfilId, u.Perfil!.Nome, u.Perfil.EscopoProprio, perms.ToHashSet(), Senhas.Selo(u.SenhaHash));
    }

    /// <summary>
    /// Incremento atômico no banco: tentativas simultâneas não se sobrescrevem (ler-e-gravar perderia falhas e
    /// enfraqueceria o bloqueio). O bloqueio só é gravado se ninguém contou outra falha nesse meio-tempo; quem
    /// contou depois grava o bloqueio maior.
    /// </summary>
    private static async Task RegistrarFalha(InovabensDb db, Usuario u)
    {
        var n = (await db.Database.SqlQuery<int>(
            $"update usuarios set tentativas_falhas = tentativas_falhas + 1 where id = {u.Id} returning tentativas_falhas as \"Value\"")
            .ToListAsync()).Single();
        var ate = DateTime.UtcNow + TempoDeBloqueio(n);
        await db.Usuarios.Where(x => x.Id == u.Id && x.TentativasFalhas == n)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.BloqueadoAte, ate));
    }

    /// <summary>
    /// Bloqueio progressivo: a partir da 5ª falha seguida, 5 min, 10, 15 (máx. 15 min); antes disso, nenhum.
    /// Teto curto porque qualquer pessoa que saiba o e-mail consegue disparar o bloqueio: com 24 h, um atacante
    /// mantinha a conta do administrador travada. A força bruta continua lenta (cerca de uma tentativa a cada 15 min).
    /// </summary>
    internal static TimeSpan? TempoDeBloqueio(int falhas) =>
        falhas < MaxFalhas ? null : TimeSpan.FromMinutes(Math.Min(5 * Math.Pow(2, falhas - MaxFalhas), 15));

    private static bool SenhaConfere(string hash, string senha) => Senhas.Confere(hash, senha);

    /// <summary>
    /// Reconfirmação de senha de quem já está logado (exclusão, troca de senha, desligar 2FA). Conta as falhas no
    /// mesmo contador do login e respeita o bloqueio: sem isso, uma sessão roubada adivinhava a senha sem limite.
    /// </summary>
    internal static async Task ReconfirmarSenhaAsync(InovabensDb db, Guid usuarioId, string? senha, string campo, string mensagem)
    {
        var usr = await db.Usuarios.AsNoTracking().SingleOrDefaultAsync(x => x.Id == usuarioId)
            ?? throw new RegraNegocioException(campo, mensagem);
        if (usr.BloqueadoAte > DateTime.UtcNow)
            throw new RegraNegocioException(campo, "Muitas tentativas erradas. Aguarde alguns minutos e tente de novo.");
        if (string.IsNullOrEmpty(senha) || !SenhaConfere(usr.SenhaHash, senha))
        {
            await RegistrarFalha(db, usr);
            throw new RegraNegocioException(campo, mensagem);
        }
        if (usr.TentativasFalhas > 0)
            await db.Usuarios.Where(x => x.Id == usuarioId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.TentativasFalhas, 0).SetProperty(x => x.BloqueadoAte, (DateTime?)null));
    }

    /* --------------------------- Minha conta --------------------------- */

    /// <summary>Troca a senha e devolve o novo selo (as sessões com o selo antigo são encerradas na revalidação).</summary>
    public async Task<string> AlterarSenhaAsync(UsuarioAtual u, AlterarSenhaForm form)
    {
        Validacao.Validar(form);
        await using var db = await fabrica.CreateDbContextAsync();
        await ReconfirmarSenhaAsync(db, u.Id, form.SenhaAtual, nameof(AlterarSenhaForm.SenhaAtual), "Senha atual incorreta");
        var usr = await db.Usuarios.SingleAsync(x => x.Id == u.Id);
        usr.SenhaHash = Senhas.Hash(form.NovaSenha);
        audit.Registrar(db, u.Id, "usuarios", u.Id, "SENHA");
        await db.SaveChangesAsync();
        return Senhas.Selo(usr.SenhaHash);
    }

    public async Task<bool> TotpAtivoAsync(Guid usuarioId)
    {
        await using var db = await fabrica.CreateDbContextAsync();
        return await db.Usuarios.Where(x => x.Id == usuarioId).Select(x => x.TotpAtivo).SingleAsync();
    }

    /// <summary>Gera e guarda (cifrado) um novo segredo TOTP; só passa a valer depois de <see cref="TotpAtivarAsync"/>.</summary>
    public async Task<ConfiguracaoTotp> TotpIniciarAsync(UsuarioAtual u)
    {
        await using var db = await fabrica.CreateDbContextAsync();
        var usr = await db.Usuarios.SingleAsync(x => x.Id == u.Id);
        if (usr.TotpAtivo) throw new RegraNegocioException("_", "2FA já está ativo");
        var segredo = Base32Encoding.ToString(KeyGeneration.GenerateRandomKey(20)).TrimEnd('=');
        usr.TotpSecret = Cripto.Cifrar(segredo, op.TokenEncKey);
        usr.TotpUltimoPasso = null;
        await db.SaveChangesAsync();
        var url = $"otpauth://totp/Inovabens:{Uri.EscapeDataString(usr.Email)}?secret={segredo}&issuer=Inovabens";
        return new ConfiguracaoTotp(segredo, url);
    }

    public async Task TotpAtivarAsync(UsuarioAtual u, string codigo)
    {
        await using var db = await fabrica.CreateDbContextAsync();
        var usr = await db.Usuarios.SingleAsync(x => x.Id == u.Id);
        if (!await CodigoTotpAceito(db, usr, codigo))
            throw new RegraNegocioException("codigo", "Código inválido");
        usr.TotpAtivo = true;
        audit.Registrar(db, u.Id, "usuarios", u.Id, "2FA_ATIVAR");
        await db.SaveChangesAsync();
    }

    public async Task TotpDesativarAsync(UsuarioAtual u, string senha, string? codigo)
    {
        await using var db = await fabrica.CreateDbContextAsync();
        await ReconfirmarSenhaAsync(db, u.Id, senha, "senha", "Senha incorreta");
        var usr = await db.Usuarios.SingleAsync(x => x.Id == u.Id);
        // código errado também conta: senha certa + chute do código não pode ser repetido sem limite
        if (usr.TotpAtivo && !await CodigoTotpAceito(db, usr, codigo))
        {
            await RegistrarFalha(db, usr);
            throw new RegraNegocioException("codigo", "Código inválido");
        }
        usr.TotpAtivo = false;
        usr.TotpSecret = null;
        usr.TotpUltimoPasso = null;
        audit.Registrar(db, u.Id, "usuarios", u.Id, "2FA_DESATIVAR");
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Confere o código (tolerância de ±1 intervalo de 30 s) e o "consome": um código só vale uma vez. A gravação do
    /// intervalo é condicional e atômica, então dois logins simultâneos com o mesmo código não passam os dois.
    /// </summary>
    private async Task<bool> CodigoTotpAceito(InovabensDb db, Usuario usr, string? codigo)
    {
        if (usr.TotpSecret is null || string.IsNullOrWhiteSpace(codigo)) return false;
        long passo;
        try
        {
            var segredo = Cripto.Decifrar(usr.TotpSecret, op.TokenEncKey);
            if (!new Totp(Base32Encoding.ToBytes(segredo)).VerifyTotp(codigo.Trim(), out passo, new VerificationWindow(previous: 1, future: 1)))
                return false;
        }
        catch { return false; }
        return await db.Usuarios
            .Where(x => x.Id == usr.Id && (x.TotpUltimoPasso == null || x.TotpUltimoPasso < passo))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.TotpUltimoPasso, passo)) == 1;
    }

    private static ResultadoLogin Falha(string msg) => new(SituacaoLogin.Falha, Mensagem: msg);
}
