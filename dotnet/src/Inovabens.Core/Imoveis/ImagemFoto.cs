using SkiaSharp;

namespace Inovabens.Core.Imoveis;

/// <summary>Tratamento de fotos com SkiaSharp: aplica a orientação EXIF, reduz e grava em JPEG.</summary>
public static class ImagemFoto
{
    /// <summary>
    /// Lado maior da foto enviada ao Magnific. Com ampliação 2x o resultado fica com até 4096 px, tamanho bom para
    /// site e impressão, e o custo (cobrado pela área gerada) fica previsível mesmo com fotos de celular de 12+ MP.
    /// </summary>
    public const int LadoMaximoEntrada = 2048;

    /// <summary>Formatos que a melhoria aceita (HEIC/AVIF/GIF ficam como foram enviados).</summary>
    public static bool Suportado(string contentType) => contentType is "image/jpeg" or "image/png" or "image/webp";

    /// <summary>
    /// Teto do JPEG enviado ao Magnific. A foto vai em base64 dentro do JSON (+33%) e o Magnific responde 413 a
    /// corpos grandes: fotos com muito detalhe (ex.: PNG de 2048 px) passavam de 2 MB e eram recusadas.
    /// </summary>
    public const int TamanhoMaximoEntrada = 1_500_000;

    /// <summary>
    /// Foto pronta para o Magnific: na orientação correta, com até <see cref="LadoMaximoEntrada"/> px, em JPEG e com até
    /// <see cref="TamanhoMaximoEntrada"/> bytes (baixa a qualidade e, se preciso, o tamanho). Null se não decodificar.
    /// </summary>
    public static byte[]? PrepararEntrada(byte[] dados)
    {
        // primeiro baixa a qualidade (quase invisível); depois reduz o lado em 20% por vez, até 512 px
        int lado = LadoMaximoEntrada, qualidade = 92;
        while (true)
        {
            var jpeg = Converter(dados, lado, qualidade);
            if (jpeg is null || jpeg.Length <= TamanhoMaximoEntrada || lado <= 512) return jpeg;
            if (qualidade > 75) qualidade -= 8;
            else lado = Math.Max(512, (int)(lado * 0.8));
        }
    }

    /// <summary>
    /// Resultado do Magnific regravado no mesmo formato da foto original (JPEG, PNG ou WebP), para que volte ao
    /// sistema com o mesmo nome de arquivo. Outros formatos viram JPEG.
    /// </summary>
    public static byte[]? PrepararResultado(byte[] dados, string contentTypeOriginal) =>
        Converter(dados, ladoMaximo: null, qualidade: 90, FormatoDe(contentTypeOriginal));

    /// <summary>Content-type gravado por <see cref="PrepararResultado"/>.</summary>
    public static string ContentTypeResultado(string contentTypeOriginal) => FormatoDe(contentTypeOriginal) switch
    {
        SKEncodedImageFormat.Png => "image/png",
        SKEncodedImageFormat.Webp => "image/webp",
        _ => "image/jpeg",
    };

    private static SKEncodedImageFormat FormatoDe(string contentType) => contentType switch
    {
        "image/png" => SKEncodedImageFormat.Png,
        "image/webp" => SKEncodedImageFormat.Webp,
        _ => SKEncodedImageFormat.Jpeg,
    };

    /// <summary>
    /// Versões da foto para o site, em WebP, uma por largura máxima (nunca amplia). A regravação descarta o EXIF,
    /// inclusive a localização GPS que o celular grava na foto. Null se não decodificar.
    /// </summary>
    public static IReadOnlyList<byte[]>? VersoesWeb(byte[] dados, IReadOnlyList<int> larguras, int qualidade = 80)
    {
        using var codec = SKCodec.Create(new SKMemoryStream(dados));
        if (codec is null || larguras.Count == 0) return null;
        // a maior largura pedida vale para a foto já girada (em pé, a largura é a altura gravada)
        var ladoGravado = codec.EncodedOrigin is SKEncodedOrigin.RightTop or SKEncodedOrigin.LeftBottom ? codec.Info.Height : codec.Info.Width;
        using var decodificada = Decodificar(codec, larguras.Max() / (double)ladoGravado);
        if (decodificada is null) return null;
        using var orientada = Orientar(decodificada, codec.EncodedOrigin);
        var bitmap = orientada ?? decodificada;

        // medidas finais calculadas sobre a foto original (já girada), não sobre a decodificação reduzida: o
        // arredondamento fica igual ao de sempre (ex.: 1200×800 → 800×533)
        var (larguraOrig, alturaOrig) = ladoGravado == codec.Info.Width ? (codec.Info.Width, codec.Info.Height) : (codec.Info.Height, codec.Info.Width);
        var versoes = new List<byte[]>(larguras.Count);
        foreach (var largura in larguras)
        {
            var escala = Math.Min(1d, largura / (double)larguraOrig);
            var (w, h) = ((int)Math.Round(larguraOrig * escala), Math.Max(1, (int)Math.Round(alturaOrig * escala)));
            using var reduzida = w != bitmap.Width || h != bitmap.Height
                ? bitmap.Resize(new SKImageInfo(w, h), new SKSamplingOptions(SKCubicResampler.Mitchell))
                : null;
            using var imagem = SKImage.FromBitmap(reduzida ?? bitmap);
            using var webp = imagem.Encode(SKEncodedImageFormat.Webp, qualidade);
            if (webp is null) return null;
            versoes.Add(webp.ToArray());
        }
        return versoes;
    }

    /// <summary>Tamanho da imagem de prévia dos links (Open Graph): 1200×630 é o padrão de WhatsApp, Facebook e LinkedIn.</summary>
    public const int CompartilhamentoLargura = 1200, CompartilhamentoAltura = 630;
    /// <summary>O WhatsApp descarta a prévia de imagens grandes (relatos de ~300 KB): fica abaixo com folga.</summary>
    public const int CompartilhamentoMaxBytes = 280 * 1024;

    /// <summary>
    /// Imagem da prévia do link: a foto recortada no centro em 1200×630, em JPEG (o WhatsApp não mostra WebP em todos os
    /// aparelhos), baixando a qualidade até caber no limite. Null se a foto não decodificar.
    /// </summary>
    public static byte[]? Compartilhamento(byte[] dados)
    {
        using var codec = SKCodec.Create(new SKMemoryStream(dados));
        if (codec is null) return null;
        var (cw, ch) = (codec.Info.Width, codec.Info.Height);
        if (codec.EncodedOrigin is SKEncodedOrigin.RightTop or SKEncodedOrigin.LeftBottom) (cw, ch) = (ch, cw);
        using var decodificada = cw <= 0 || ch <= 0 ? null
            : Decodificar(codec, Math.Max(CompartilhamentoLargura / (double)cw, CompartilhamentoAltura / (double)ch));
        if (decodificada is null) return null;
        using var orientada = Orientar(decodificada, codec.EncodedOrigin);
        var b = orientada ?? decodificada;

        const double proporcao = CompartilhamentoLargura / (double)CompartilhamentoAltura;
        var (w, h) = b.Width / (double)b.Height > proporcao
            ? ((int)Math.Round(b.Height * proporcao), b.Height)
            : (b.Width, (int)Math.Round(b.Width / proporcao));
        var origem = SKRectI.Create((b.Width - w) / 2, (b.Height - h) / 2, w, h);
        using var saida = new SKBitmap(CompartilhamentoLargura, CompartilhamentoAltura);
        using (var c = new SKCanvas(saida))
        {
            c.Clear(SKColors.White);
            using var imagem = SKImage.FromBitmap(b);
            c.DrawImage(imagem, origem, SKRect.Create(CompartilhamentoLargura, CompartilhamentoAltura), new SKSamplingOptions(SKCubicResampler.Mitchell));
        }
        using var final = SKImage.FromBitmap(saida);
        byte[]? jpeg = null;
        for (var q = 82; q >= 40; q -= 8)
        {
            using var d = final.Encode(SKEncodedImageFormat.Jpeg, q);
            jpeg = d?.ToArray();
            if (jpeg is null || jpeg.Length <= CompartilhamentoMaxBytes) break;
        }
        return jpeg;
    }

    private static byte[]? Converter(byte[] dados, int? ladoMaximo, int qualidade, SKEncodedImageFormat formato = SKEncodedImageFormat.Jpeg)
    {
        using var codec = SKCodec.Create(new SKMemoryStream(dados));
        if (codec is null) return null;
        var maior = Math.Max(codec.Info.Width, codec.Info.Height);
        using var decodificada = Decodificar(codec, ladoMaximo is { } lm && maior > 0 ? lm / (double)maior : 1);
        if (decodificada is null) return null;

        using var orientada = Orientar(decodificada, codec.EncodedOrigin);
        var bitmap = orientada ?? decodificada;
        var escala = ladoMaximo is { } max ? Math.Min(1d, max / (double)Math.Max(bitmap.Width, bitmap.Height)) : 1d;
        using var reduzida = escala < 1
            ? bitmap.Resize(new SKImageInfo((int)Math.Round(bitmap.Width * escala), (int)Math.Round(bitmap.Height * escala)),
                new SKSamplingOptions(SKCubicResampler.Mitchell))
            : null;

        using var imagem = SKImage.FromBitmap(reduzida ?? bitmap);
        using var codificada = imagem.Encode(formato, qualidade);
        return codificada?.ToArray();
    }

    /// <summary>
    /// Teto de pixels decodificados (40 MP ≈ 160 MB em memória). O arquivo tem no máximo 25 MB, mas um PNG pequeno pode
    /// declarar 30000×30000 px e exigir GBs ao decodificar, derrubando o servidor (1 GB) inteiro.
    /// </summary>
    public const long PixelsMaximos = 40_000_000;

    /// <summary>
    /// Decodifica sem passar do teto de pixels. Quando o resultado vai ser reduzido (<paramref name="escala"/> &lt; 1),
    /// o JPEG já é decodificado menor (1/2, 1/4, 1/8), com folga de 2x para a redução final manter a nitidez; assim fotos
    /// de câmeras de 100+ MP continuam funcionando. Null se não decodificar ou passar do teto.
    /// </summary>
    private static SKBitmap? Decodificar(SKCodec codec, double escala)
    {
        var info = codec.Info;
        if (info.Width <= 0 || info.Height <= 0) return null;
        var tamanho = escala * 2 < 1 ? codec.GetScaledDimensions((float)(escala * 2)) : info.Size;
        if (tamanho.Width <= 0 || tamanho.Height <= 0 || (long)tamanho.Width * tamanho.Height > PixelsMaximos) return null;
        return SKBitmap.Decode(codec, info.WithSize(tamanho));
    }

    /// <summary>Gira a imagem conforme o EXIF (fotos de celular). Espelhamentos, raros, ficam como estão. Null = já está certa.</summary>
    private static SKBitmap? Orientar(SKBitmap b, SKEncodedOrigin origem)
    {
        var graus = origem switch
        {
            SKEncodedOrigin.BottomRight => 180,
            SKEncodedOrigin.RightTop => 90,
            SKEncodedOrigin.LeftBottom => 270,
            _ => 0,
        };
        if (graus == 0) return null;
        var (w, h) = graus == 180 ? (b.Width, b.Height) : (b.Height, b.Width);
        var r = new SKBitmap(w, h, b.ColorType, b.AlphaType);
        using var c = new SKCanvas(r);
        c.Translate(w / 2f, h / 2f);
        c.RotateDegrees(graus);
        c.Translate(-b.Width / 2f, -b.Height / 2f);
        using var imagem = SKImage.FromBitmap(b);
        c.DrawImage(imagem, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest)); // giro de 90/180°: sem interpolação
        return r;
    }
}
