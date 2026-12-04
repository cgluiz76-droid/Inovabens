using System.Collections.Concurrent;
using Inovabens.Core.Imoveis;
using Inovabens.Core.Servicos;
using Microsoft.Extensions.Caching.Memory;

namespace Inovabens.Web;

/// <summary>
/// Fotos do Drive reduzidas para a tela (?l=400 nas listas e miniaturas, ?l=1200 nas fotos grandes), em WebP, e a
/// imagem de prévia dos links das páginas de imóvel. A foto original pode ter vários MB; a reduzida tem dezenas de KB.
/// O resultado fica em memória (até 64 MB): o id do arquivo do Drive faz parte da chave, então foto trocada nunca
/// reaproveita a versão antiga.
/// </summary>
public sealed class FotosReduzidas : IDisposable
{
    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 64L * 1024 * 1024 });
    // um processamento por foto: pedidos simultâneos da mesma foto esperam o primeiro em vez de baixar e decodificar de novo
    private readonly ConcurrentDictionary<object, Lazy<Task<byte[]?>>> emAndamento = new();
    // poucas fotos baixadas e decodificadas ao mesmo tempo: cada uma pode ocupar até ~160 MB (servidor de 1 GB)
    private readonly SemaphoreSlim vagas = new(2);

    public static bool Reduzivel(string contentType) => ImagemFoto.Suportado(contentType);

    /// <summary>Versão WebP com a largura pedida (nunca amplia), a partir de um original já em mãos; null se não decodificar.</summary>
    public byte[]? Obter(string arquivoId, int largura, Func<byte[]> original)
    {
        var chave = (arquivoId, largura);
        if (cache.TryGetValue(chave, out byte[]? pronto)) return pronto;
        vagas.Wait();
        try
        {
            var versao = ImagemFoto.VersoesWeb(original(), [largura])?[0];
            Guardar(chave, versao);
            return versao;
        }
        finally { vagas.Release(); }
    }

    /// <summary>
    /// Versão WebP com a largura pedida, baixando o original só se ainda não estiver em memória. Null se o original não
    /// existir, não for imagem reduzível ou não decodificar.
    /// </summary>
    public Task<byte[]?> ObterAsync(string arquivoId, int largura, Func<Task<ConteudoArquivo?>> original) =>
        Unico((arquivoId, largura), async () =>
            await original() is { } o && Reduzivel(o.Tipo) ? ImagemFoto.VersoesWeb(o.Dados, [largura])?[0] : null);

    /// <summary>Imagem de prévia do link (1200×630) da foto de abertura, gerada uma vez por foto.</summary>
    public Task<byte[]?> CompartilhamentoAsync(string arquivoId, Func<Task<byte[]?>> gerar) => Unico(("og", arquivoId), gerar);

    /// <summary>Já reduzida e em memória? (evita baixar o original do Drive).</summary>
    public byte[]? EmMemoria(string arquivoId, int largura) => cache.TryGetValue((arquivoId, largura), out byte[]? v) ? v : null;

    private async Task<byte[]?> Unico(object chave, Func<Task<byte[]?>> gerar)
    {
        if (cache.TryGetValue(chave, out byte[]? pronto)) return pronto;
        return await emAndamento.GetOrAdd(chave, _ => new Lazy<Task<byte[]?>>(() => Gerar(chave, gerar))).Value;
    }

    private async Task<byte[]?> Gerar(object chave, Func<Task<byte[]?>> gerar)
    {
        try
        {
            await vagas.WaitAsync();
            try
            {
                var r = await gerar();
                Guardar(chave, r);
                return r;
            }
            finally { vagas.Release(); }
        }
        finally { emAndamento.TryRemove(chave, out _); }
    }

    private void Guardar(object chave, byte[]? valor)
    {
        if (valor is not null)
            cache.Set(chave, valor, new MemoryCacheEntryOptions { Size = valor.Length, SlidingExpiration = TimeSpan.FromHours(12) });
    }

    public void Dispose()
    {
        cache.Dispose();
        vagas.Dispose();
    }
}
