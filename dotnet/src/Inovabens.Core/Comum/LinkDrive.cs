using System.Text.RegularExpressions;

namespace Inovabens.Core.Comum;

/// <summary>
/// Link colado de um arquivo do Google Drive (documentos acima de 25 MB, que o sistema não envia).
/// Só aceita endereços do Google, para o link não virar porta para outro site.
/// </summary>
public static partial class LinkDrive
{
    public const int TamanhoMaximo = 500;

    /// <summary>Link limpo e validado; erro de regra no <paramref name="campo"/> se não for do Drive.</summary>
    public static string Validar(string? link, string campo)
    {
        var t = Texto.Limpo(link) ?? throw new RegraNegocioException(campo, "Cole o link do arquivo no Google Drive.");
        if (t.Length > TamanhoMaximo) throw new RegraNegocioException(campo, "Link muito longo.");
        if (!Uri.TryCreate(t, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || uri.Host is not ("drive.google.com" or "docs.google.com"))
            throw new RegraNegocioException(campo, "Use o link de compartilhamento do Google Drive (https://drive.google.com/…).");
        return t;
    }

    /// <summary>Id do arquivo no link (".../file/d/ID/view" ou "...?id=ID"); null se o link não traz.</summary>
    public static string? IdArquivo(string? link) =>
        link is null ? null : RegexId().Match(link) is { Success: true } m ? m.Groups[1].Value.Length > 0 ? m.Groups[1].Value : m.Groups[2].Value : null;

    /// <summary>Endereço que baixa direto (o Drive confirma antes quando o arquivo é grande); sem id, o próprio link.</summary>
    public static string Download(string link) =>
        IdArquivo(link) is { } id ? $"https://drive.google.com/uc?export=download&id={id}" : link;

    [GeneratedRegex(@"/d/([\w-]{10,})|[?&]id=([\w-]{10,})")]
    private static partial Regex RegexId();
}
