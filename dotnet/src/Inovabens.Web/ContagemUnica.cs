using Microsoft.Extensions.Caching.Memory;

namespace Inovabens.Web;

/// <summary>
/// Conta cada visitante uma vez por janela nas medições das páginas públicas (visita, clique no WhatsApp). As rotas são
/// abertas: sem isto, um robô com navegador falso gravava uma linha no banco a cada pedido, sem limite.
/// Só fica em memória (endereço + página + tipo, por 30 min); nada do visitante vai para o banco.
/// </summary>
public sealed class ContagemUnica : IDisposable
{
    private readonly MemoryCache vistos = new(new MemoryCacheOptions { SizeLimit = 200_000 });

    /// <summary>True na primeira vez da chave na janela (então conta); false nas repetições.</summary>
    public bool Primeira(string chave)
    {
        if (vistos.TryGetValue(chave, out _)) return false;
        vistos.Set(chave, true, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(30) });
        return true;
    }

    public void Dispose() => vistos.Dispose();
}
