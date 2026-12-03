using Raf.Domain.Requests;

namespace Raf.Domain.Tests;

/// <summary>Crear un login a partir de un request o sample (Ticket-048).</summary>
public sealed class AppLoginFromRequestTests
{
    private static readonly RequestSpec Request = RequestSpec.Empty with
    {
        Method = "POST", Url = "{{baseUrl}}/login", Headers = [new("X-A", "1"), new("X-B", "2", Enabled: false)],
        Body = new BodySpec(BodyType.Json, "{}"), Auth = AuthSpec.Inherit,
    };

    [Fact]
    public void Sin_extraccion_usa_el_token_por_defecto()
    {
        var login = AppLogin.FromRequest(Request);

        Assert.True(login.Enabled);
        Assert.Equal(AppLogin.Default.TokenPath, login.TokenPath);
        Assert.Equal(Request with { Auth = AuthSpec.None }, login.Request);
        Assert.Equal(AppLoginProblem.None, login.Problem());
    }

    [Fact]
    public void La_primera_extraccion_activa_es_el_token()
    {
        var login = AppLogin.FromRequest(Request with
        {
            Extractions = [new("viejo", ExtractionSource.Body, "$.x", Enabled: false), new("jwt", ExtractionSource.Header, "X-Token")],
        });

        Assert.Equal((true, "jwt", ExtractionSource.Header, "X-Token"), (login.Enabled, login.Variable, login.TokenSource, login.TokenPath));
        Assert.Null(login.Request.Extractions);
    }

    [Fact]
    public void Si_falta_algo_queda_apagado() =>
        Assert.False(AppLogin.FromRequest(Request with { Url = " ", Extractions = [new("jwt", ExtractionSource.Body, "$.t")] }).Enabled);

    [Fact]
    public void Aplica_lo_que_sobreescribe_el_sample()
    {
        var body = new BodySpec(BodyType.Json, "{\"user\":\"ana\"}");
        var login = AppLogin.FromRequest(Request, SampleOverrides.Empty with { Url = "{{baseUrl}}/otro", Body = body });
        Assert.Equal(("{{baseUrl}}/otro", body), (login.Request.Url, login.Request.Body));
    }

    [Theory]
    [InlineData(AuthType.Basic, AuthType.Basic)]
    [InlineData(AuthType.ApiKey, AuthType.ApiKey)]
    [InlineData(AuthType.Bearer, AuthType.None)]
    public void La_auth_heredada_se_copia_salvo_el_token(AuthType app, AuthType expected) =>
        Assert.Equal(expected, AppLogin.FromRequest(Request, null, new AuthSpec(app)).Request.Auth.Type);
}
