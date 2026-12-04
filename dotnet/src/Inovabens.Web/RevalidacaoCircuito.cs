using Inovabens.Core.Comum;
using Inovabens.Core.Servicos;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;

namespace Inovabens.Web;

/// <summary>
/// Revalida o usuário das telas interativas. O cookie só é conferido em requisições HTTP, e o circuito do Blazor
/// pode ficar aberto por horas: sem isto, quem foi desativado ou teve a senha trocada seguia usando a aba aberta
/// com as permissões antigas. Desativado ou senha trocada: a sessão cai (a tela leva ao login). Perfil ou
/// permissões mudados: a tela passa a usar os novos na hora.
/// </summary>
public sealed class RevalidacaoCircuito(ILoggerFactory log, IServiceScopeFactory escopos)
    : RevalidatingServerAuthenticationStateProvider(log)
{
    /// <summary>Intervalo de revalidação do circuito e do cookie.</summary>
    public static readonly TimeSpan Intervalo = TimeSpan.FromMinutes(5);

    protected override TimeSpan RevalidationInterval => Intervalo;

    protected override async Task<bool> ValidateAuthenticationStateAsync(AuthenticationState estado, CancellationToken ct)
    {
        var sessao = UsuarioAtual.De(estado.User);
        if (sessao is null) return true; // visitante: nada a revalidar
        await using var escopo = escopos.CreateAsyncScope();
        var atual = await escopo.ServiceProvider.GetRequiredService<AuthService>().RecarregarAsync(sessao.Id);
        // selo diferente = a senha foi trocada (por ele ou por um administrador) depois deste login
        if (atual is null || atual.Selo != sessao.Selo) return false;
        if (atual.PerfilId != sessao.PerfilId || atual.EscopoProprio != sessao.EscopoProprio
            || !atual.Permissoes.SetEquals(sessao.Permissoes) || atual.Nome != sessao.Nome || atual.PerfilNome != sessao.PerfilNome)
            SetAuthenticationState(Task.FromResult(new AuthenticationState(atual.ParaPrincipal())));
        return true;
    }
}
