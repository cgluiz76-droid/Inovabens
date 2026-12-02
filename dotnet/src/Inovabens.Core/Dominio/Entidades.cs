using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;

namespace Inovabens.Core.Dominio;

// Entidades mapeadas para as tabelas do PostgreSQL (o esquema é mantido pelos scripts SQL em
// Dados/Migracoes, não por migrations do EF). Colunas: snake_case do nome da propriedade.
// Navegações levam [JsonIgnore] para não vazarem na auditoria (ex.: senha_hash do corretor).

[Table("imoveis")]
public class Imovel
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Codigo { get; set; } = "";
    public FinalidadeImovel Finalidade { get; set; } = FinalidadeImovel.VENDA;
    public SituacaoImovel Situacao { get; set; } = SituacaoImovel.CAPTACAO;
    public string Tipo { get; set; } = "";
    public string? Subtipo { get; set; }
    public string Titulo { get; set; } = "";
    public string? DescricaoPublica { get; set; }
    public string? DescricaoInterna { get; set; }
    public string? Cep { get; set; }
    public string? Logradouro { get; set; }
    public string? Numero { get; set; }
    public string? Complemento { get; set; }
    public string? Bairro { get; set; }
    public string? Cidade { get; set; }
    public string? Uf { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public bool EnderecoPublico { get; set; }
    public string? Matricula { get; set; }
    public string? Cartorio { get; set; }
    public string? InscricaoMunicipal { get; set; }
    /// <summary>Contas de consumo: concessionária e código da conta (cliente/instalação) de água e de luz.</summary>
    public string? ConcessionariaAgua { get; set; }
    public string? CodigoContaAgua { get; set; }
    public string? ConcessionariaLuz { get; set; }
    public string? CodigoContaLuz { get; set; }
    /// <summary>Financeiro/BPO: responsável que recebe os lançamentos (cartão no WhatsApp) — ver <c>BpoService</c>.</summary>
    public string? BpoNome { get; set; }
    public string? BpoWhatsapp { get; set; }
    public string? BpoEmail { get; set; }
    public decimal? AreaTotalM2 { get; set; }
    public decimal? AreaConstruidaM2 { get; set; }
    public decimal? AreaUtilM2 { get; set; }
    public int? Quartos { get; set; }
    public int? Suites { get; set; }
    public int? Banheiros { get; set; }
    public int? Vagas { get; set; }
    public decimal? PrecoVenda { get; set; }
    public decimal? PrecoLocacao { get; set; }
    /// <summary>Código de referência dos anúncios (ex.: CA0060), o mesmo usado no Imobibrasil e nos portais.</summary>
    public string? Referencia { get; set; }
    /// <summary>Id do anúncio no Imobibrasil (www.inovabens.com.br/imovel/{id}); reimportar atualiza em vez de duplicar.</summary>
    public long? ImobibrasilId { get; set; }
    public decimal? AreaTerrenoM2 { get; set; }
    public decimal? TerrenoFrenteM { get; set; }
    public decimal? TerrenoFundoM { get; set; }
    public decimal? TerrenoEsquerdaM { get; set; }
    public decimal? TerrenoDireitaM { get; set; }
    public string? Zona { get; set; }
    public string? Regiao { get; set; }
    public string? PontoReferencia { get; set; }
    public string? Pavimento { get; set; }
    public int? AnoConstrucao { get; set; }
    public int? Salas { get; set; }
    public bool AceitaPermuta { get; set; }
    public bool EmCondominio { get; set; }
    public decimal? ValorCondominio { get; set; }
    public decimal? ValorIptu { get; set; }
    /// <summary>Vídeo do anúncio no YouTube.</summary>
    public string? VideoUrl { get; set; }
    /// <summary>Acompanhamento do projeto (engenharia), como era no Notion: Não iniciada, Em andamento, Concluído.</summary>
    public string? ProjetoStatus { get; set; }
    /// <summary>Etapa da estratégia (Aguardando início, Desenvolvimento técnico, ... Vitrine).</summary>
    public string? ProjetoEtapa { get; set; }
    public DateOnly? ProjetoPrevisaoEntrega { get; set; }
    public bool DivulgarSite { get; set; }
    public Guid? CorretorResponsavelId { get; set; }
    /// <summary>Nome da pasta principal do imóvel no Google Drive (campo "Nome do Imóvel", também exibido na lista).</summary>
    public string? NomeDrive { get; set; }
    /// <summary>Id da pasta principal no Drive; null enquanto ainda não foi criada.</summary>
    public string? DrivePastaId { get; set; }
    /// <summary>Pasta "08 - Locação" (imóvel para alugar), com uma subpasta por contrato.</summary>
    public string? DrivePastaLocacaoId { get; set; }
    /// <summary>A pasta do Drive ainda tem o nome antigo (código trocado na migração 0027); a aplicação renomeia.</summary>
    public bool DriveRenomear { get; set; }
    /// <summary>Código anterior (IMV-000012), antes do padrão do Imobibrasil; só para busca.</summary>
    public string? CodigoAntigo { get; set; }
    /// <summary>Empreendimento a que este lote ou área remanescente pertence (o imóvel da matrícula de origem).</summary>
    public Guid? EmpreendimentoId { get; set; }
    /// <summary>Matrícula de onde a unidade saiu: o empreendimento (fase 1) ou uma área remanescente desmembrada de novo.</summary>
    public Guid? OrigemId { get; set; }
    public Guid? DesmembramentoId { get; set; }
    /// <summary>LOTE ou REMANESCENTE (<see cref="TipoUnidade"/>); null = imóvel comum ou o próprio empreendimento.</summary>
    public string? UnidadeTipo { get; set; }
    /// <summary>Como a unidade é chamada na matrícula e no anúncio ("Lote 3 - Quadra A").</summary>
    public string? UnidadeIdentificacao { get; set; }
    /// <summary>Número do código (TE0043-07 = 7, TE0043-R2 = 2).</summary>
    public int? UnidadeNumero { get; set; }
    /// <summary>jsonb livre (atributos extras).</summary>
    public string? Atributos { get; set; } = "{}";
    public DateTime CriadoEm { get; set; } = DateTime.UtcNow;
    public DateTime AtualizadoEm { get; set; } = DateTime.UtcNow;
    public DateTime? ExcluidoEm { get; set; }

    [JsonIgnore] public Usuario? Corretor { get; set; }
    [JsonIgnore] public List<ImovelCaracteristica> Caracteristicas { get; set; } = [];
    [JsonIgnore] public List<ImovelMidia> Midias { get; set; } = [];
    [JsonIgnore] public List<ImovelProprietario> Proprietarios { get; set; } = [];
    [JsonIgnore] public List<ImovelEnvolvido> Envolvidos { get; set; } = [];

    /// <summary>Cópia rasa, usada para registrar o "antes" na auditoria.</summary>
    public Imovel Copia() => (Imovel)MemberwiseClone();
}

[Table("imovel_caracteristicas")]
public class ImovelCaracteristica
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ImovelId { get; set; }
    public string Chave { get; set; } = "";
    public string? Valor { get; set; }
    public bool Publico { get; set; } = true;
    /// <summary>Características, Cômodos ou Proximidades (como no Imobibrasil); null = sem grupo.</summary>
    public string? Grupo { get; set; }
}

[Table("imovel_midias")]
public class ImovelMidia
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ImovelId { get; set; }
    public TipoMidia Tipo { get; set; } = TipoMidia.FOTO;
    /// <summary>Id do arquivo no Google Drive.</summary>
    public string ArquivoChave { get; set; } = "";
    /// <summary>Subpasta do imóvel no Drive (1 a 6, ver <c>SubpastasDrive</c>); null nos arquivos anteriores ao Drive.</summary>
    public short? Subpasta { get; set; }
    public string? NomeOriginal { get; set; }
    public string? Legenda { get; set; }
    public int Ordem { get; set; }
    public bool Capa { get; set; }
    /// <summary>Marcada pelo usuário para ir ao site (só fotos e vídeos); fotos públicas ganham cópia no R2.</summary>
    public bool Publica { get; set; }
    /// <summary>Escolhida para a página de temporada do site (pode não ser pública na venda); também ganha cópia no R2.</summary>
    public bool Temporada { get; set; }
    /// <summary>Capa da página e do cartão de temporada (uma por imóvel; pode diferir da capa de venda).</summary>
    public bool CapaTemporada { get; set; }
    public DateTime CriadoEm { get; set; } = DateTime.UtcNow;
    /// <summary>Foto como foi enviada, guardada quando o Magnific gera a versão melhorada (que vira ArquivoChave).</summary>
    public string? ArquivoOriginalChave { get; set; }
    public StatusMelhoria? MelhoriaStatus { get; set; }
    /// <summary>task_id do Magnific enquanto a melhoria está em processamento.</summary>
    public string? MelhoriaTarefa { get; set; }
    public string? MelhoriaErro { get; set; }
    public DateTime? MelhoriaAtualizadaEm { get; set; }
    /// <summary>Prefixo da cópia pública no R2 (…-400.webp, -800.webp, -1200.webp, -1920.webp); null = não publicada.</summary>
    public string? PublicaChave { get; set; }
    /// <summary>Id do arquivo do Drive que gerou a cópia pública (outro valor = a foto mudou e é publicada de novo).</summary>
    public string? PublicadaArquivo { get; set; }
    public DateTime? PublicadaEm { get; set; }
    /// <summary>A cópia pública já tem a versão de 800 px (fotos publicadas antes dela ganham aos poucos).</summary>
    public bool PublicadaMedia { get; set; }
    public string? PublicacaoErro { get; set; }
}

[Table("imovel_proprietarios")]
public class ImovelProprietario
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ImovelId { get; set; }
    public Guid PessoaId { get; set; }
    public decimal Percentual { get; set; } = 100;
    public bool Principal { get; set; }
    public DateOnly? InicioEm { get; set; }
    public DateOnly? FimEm { get; set; }
    [JsonIgnore] public Pessoa? Pessoa { get; set; }
}

/// <summary>Valor de uma integração salvo pela tela (chave do <see cref="CatalogoConfiguracoes"/>); segredos vêm cifrados.</summary>
[Table("configuracoes")]
public class Configuracao
{
    [Key] public string Chave { get; set; } = "";
    public string Valor { get; set; } = "";
    public bool Cifrado { get; set; }
    public DateTime AtualizadoEm { get; set; } = DateTime.UtcNow;
    public Guid? AtualizadoPor { get; set; }
}

/// <summary>Tipo de regularização (Escritura, Registro...): cadastro da Administração; regularizacoes.tipo guarda o nome.</summary>
[Table("tipos_regularizacao")]
public class TipoRegularizacao
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Nome { get; set; } = "";
    public bool Ativo { get; set; } = true;
}

/// <summary>Tipo de imóvel, mantido na Administração; imoveis.tipo guarda o nome (renomear propaga por FK).</summary>
[Table("tipos_imovel")]
public class TipoImovel
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Nome { get; set; } = "";
    public bool Ativo { get; set; } = true;
    /// <summary>Duas letras do código dos imóveis deste tipo (CA0108, TE0044...).</summary>
    public string PrefixoCodigo { get; set; } = "OU";
}

[Table("imovel_envolvidos")]
public class ImovelEnvolvido
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ImovelId { get; set; }
    public Guid PessoaId { get; set; }
    /// <summary>Código do perfil de pessoa (tabela perfis_pessoa).</summary>
    public string Papel { get; set; } = "";
    public string? Observacao { get; set; }
    [JsonIgnore] public Pessoa? Pessoa { get; set; }
}

[Table("regularizacoes")]
public class Regularizacao
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ImovelId { get; set; }
    /// <summary>Nome do tipo (tipos_regularizacao.nome).</summary>
    public string Tipo { get; set; } = "";
    public StatusRegularizacao Status { get; set; } = StatusRegularizacao.NAO_INICIADA;
    public Guid? ProfissionalId { get; set; }
    public DateOnly? PrazoPrevisto { get; set; }
    public DateOnly? ConcluidaEm { get; set; }
    public decimal? CustoEstimado { get; set; }
    public string? Descricao { get; set; }
    public DateTime CriadoEm { get; set; } = DateTime.UtcNow;
    public DateTime AtualizadoEm { get; set; } = DateTime.UtcNow;
    public DateTime? ExcluidoEm { get; set; }
    [JsonIgnore] public Pessoa? Profissional { get; set; }

    public Regularizacao Copia() => (Regularizacao)MemberwiseClone();
}

[Table("usuarios")]
public class Usuario
{
    public Guid Id { get; set; }
    public string Nome { get; set; } = "";
    public string Email { get; set; } = "";
    [JsonIgnore] public string SenhaHash { get; set; } = "";
    public Guid PerfilId { get; set; }
    public bool Ativo { get; set; } = true;
    [JsonIgnore] public string? TotpSecret { get; set; }
    public bool TotpAtivo { get; set; }
    /// <summary>Último intervalo TOTP (30 s) aceito: códigos desse intervalo ou anteriores são recusados.</summary>
    [JsonIgnore] public long? TotpUltimoPasso { get; set; }
    public int TentativasFalhas { get; set; }
    public DateTime? BloqueadoAte { get; set; }
    public DateTime? UltimoLoginEm { get; set; }
    public DateTime CriadoEm { get; set; } = DateTime.UtcNow;
    public DateTime AtualizadoEm { get; set; } = DateTime.UtcNow;
    public DateTime? ExcluidoEm { get; set; }
    [JsonIgnore] public Perfil? Perfil { get; set; }
}

[Table("perfis")]
public class Perfil
{
    public Guid Id { get; set; }
    public string Nome { get; set; } = "";
    public string? Descricao { get; set; }
    /// <summary>true = só enxerga registros pelos quais é responsável (Corretor).</summary>
    public bool EscopoProprio { get; set; }
}

[Table("permissoes")]
public class Permissao
{
    public Guid Id { get; set; }
    public string Codigo { get; set; } = "";
    public string? Descricao { get; set; }
}

[Table("perfil_permissoes")]
public class PerfilPermissao
{
    public Guid PerfilId { get; set; }
    public Guid PermissaoId { get; set; }
    [JsonIgnore] public Permissao? Permissao { get; set; }
}

/// <summary>Trilha de auditoria. O banco bloqueia UPDATE/DELETE (trigger trg_audit_imutavel).</summary>
[Table("audit_log")]
public class AuditLog
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? UsuarioId { get; set; }
    public string Entidade { get; set; } = "";
    public Guid? EntidadeId { get; set; }
    public string Acao { get; set; } = "";
    public string? ValoresAntes { get; set; }
    public string? ValoresDepois { get; set; }
    public string? Ip { get; set; }
    public DateTime CriadoEm { get; set; } = DateTime.UtcNow;
}
