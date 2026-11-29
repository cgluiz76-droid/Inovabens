using Inovabens.Core;
using Inovabens.Core.Comum;
using Inovabens.Core.Dominio;
using Inovabens.Core.Imoveis;
using Inovabens.Core.Locacao;
using Inovabens.Core.Pessoas;
using Inovabens.Core.Servicos;
using Microsoft.Extensions.DependencyInjection;

namespace Inovabens.Tests;

/// <summary>Escolha de imóvel e busca das listas da Locação (mesmo padrão da venda).</summary>
[Collection(BancoDeTeste.Nome)]
[Trait("Categoria", "Integracao")]
public class LocacaoListasTests : IAsyncLifetime
{
    private IServiceScope _escopo = default!;
    private T S<T>() where T : notnull => _escopo.ServiceProvider.GetRequiredService<T>();

    public Task InitializeAsync()
    {
        _escopo = ExtratoComprovantesTests.Compartilhado.CreateScope();
        _escopo.ServiceProvider.GetRequiredService<ContextoConexao>().Ip = "127.0.0.1";
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _escopo.Dispose();
        return Task.CompletedTask;
    }

    private async Task<UsuarioAtual> Admin() => (await S<AuthService>().LoginAsync("admin@inovabens.com.br", BancoFixture.Senha, null)).Usuario!;
    private static string Unico(string nome) => $"{nome} {Guid.NewGuid().ToString("N")[..6]}";

    private Task<Guid> Imovel(UsuarioAtual u, FinalidadeImovel fin, SituacaoImovel sit) => S<ImoveisService>().CriarAsync(u, new ImovelForm
    {
        NomeDrive = Unico("Lista"), Titulo = Unico("Casa"), Tipo = "casa", Finalidade = fin, Situacao = sit, PrecoLocacao = 1000, PrecoVenda = 100000,
    });

    [Fact]
    public async Task Contrato_so_oferece_imovel_disponivel_para_locacao_e_sem_contrato()
    {
        var admin = await Admin();
        var livre = await Imovel(admin, FinalidadeImovel.LOCACAO, SituacaoImovel.DISPONIVEL);
        var ambos = await Imovel(admin, FinalidadeImovel.AMBOS, SituacaoImovel.DISPONIVEL);
        var soVenda = await Imovel(admin, FinalidadeImovel.VENDA, SituacaoImovel.DISPONIVEL);
        var captacao = await Imovel(admin, FinalidadeImovel.LOCACAO, SituacaoImovel.CAPTACAO);
        var comContrato = await Imovel(admin, FinalidadeImovel.LOCACAO, SituacaoImovel.DISPONIVEL);

        var loc = S<LocacaoService>();
        var form = await loc.NovoParaImovelAsync(admin, comContrato);
        form.Inicio = DatasBR.Hoje();
        form.Partes.Add(new ParteForm { PessoaId = await S<PessoasService>().CriarAsync(admin, new PessoaForm { NomeRazao = Unico("Inquilino") }), Papel = PapelContratoLocacao.LOCATARIO });
        var contrato = await loc.CriarAsync(admin, form); // rascunho já "ocupa" o imóvel

        var opcoes = S<OpcoesService>();
        var ids = (await opcoes.ImoveisParaLocacaoAsync(admin)).Select(o => o.Id).ToList();
        Assert.Contains(livre, ids);
        Assert.Contains(ambos, ids);
        Assert.DoesNotContain(soVenda, ids);
        Assert.DoesNotContain(captacao, ids);
        Assert.DoesNotContain(comContrato, ids);
        // editando o contrato, o imóvel dele continua na lista
        Assert.Contains(comContrato, (await opcoes.ImoveisParaLocacaoAsync(admin, comContrato)).Select(o => o.Id));

        // a busca da lista acha o contrato pelo código (LOC-0000) e pelo número
        var codigo = (await loc.ObterAsync(admin, contrato)).Contrato.Codigo;
        Assert.Contains(await loc.ListarAsync(admin, termo: codigo), c => c.Id == contrato);
        Assert.Contains(await loc.ListarAsync(admin, termo: int.Parse(codigo[4..]).ToString()), c => c.Id == contrato);

        // busca de chamados por código/título/imóvel: a consulta precisa traduzir para SQL (código não é coluna)
        await S<ManutencaoService>().ListarAsync(admin, new FiltroChamados(SoAbertos: false, Termo: "MAN-0001"));
        await S<ManutencaoService>().ListarAsync(admin, new FiltroChamados(SoAbertos: false, Termo: "vazamento"));
    }
}
