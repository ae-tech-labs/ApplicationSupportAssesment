using System.Net;
using FluentAssertions;

namespace MercadoVerde.WebApi.IntegrationTests;

/// <summary>
/// Prueba de humo de integración: la aplicación arranca, siembra la base y el
/// endpoint de catálogo responde 200 ante un término normal.
/// </summary>
public class CatalogoEndpointTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public CatalogoEndpointTests(TestWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task BuscarProductos_DevuelveOk()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/productos/buscar?termino=mouse");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task PeticionSinCorrelationId_GeneraYDevuelveHeader()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/productos/buscar?termino=mouse");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.TryGetValues("X-Correlation-Id", out var valores).Should().BeTrue();
        valores!.Single().Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task PeticionConCorrelationIdValido_PropagaMismoIdentificador()
    {
        var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/productos/buscar?termino=mouse");
        request.Headers.Add("X-Correlation-Id", "soporte-trace-2026-01");

        var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.GetValues("X-Correlation-Id").Single().Should().Be("soporte-trace-2026-01");
    }

    [Fact]
    public async Task PeticionConCorrelationIdInvalido_ReemplazaPorUnoSeguro()
    {
        var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/productos/buscar?termino=mouse");
        request.Headers.Add("X-Correlation-Id", "id invalido con espacios!");

        var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var devuelto = response.Headers.GetValues("X-Correlation-Id").Single();
        devuelto.Should().NotBe("id invalido con espacios!");
        devuelto.Should().MatchRegex("^[a-f0-9]{32}$");
    }
}
