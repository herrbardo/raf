using Raf.Client.Core.Execution;
using Raf.Contracts;
using Raf.Domain.Requests;

namespace Raf.Client.Core.Tests;

/// <summary>El request con las variables reemplazadas, sin exponer secretos (Ticket-046).</summary>
public sealed class RequestPreviewTests
{
    private static VariableDto Var(string key, string? value, bool secret = false) => new(Guid.NewGuid(), null, key, value, secret, 1, 1);

    private static readonly VariableContext Variables = VariableContext.From(
        [
            Var("baseUrl", "https://api.example.com"), Var("id", "42"), Var("clave", "valor-secreto", secret: true),
            Var("ilegible", null, secret: true), Var("anidada", "x-{{clave}}"), Var("publica", "valor-publico"),
        ], null, new Dictionary<string, string> { ["token"] = "token-de-sesion" });

    private static string[] Lines(RequestPreview preview) => preview.Text.ReplaceLineEndings("\n").Split('\n');

    [Fact]
    public void Reemplaza_las_variables_y_oculta_los_secretos()
    {
        var spec = RequestSpec.Empty with
        {
            Method = "POST", Url = "{{baseUrl}}/pedidos/{{id}}",
            QueryParams = [new("q", "a b"), new("k", "{{clave}}"), new("falta", "{{nada}}"), new("no", "x", Enabled: false)],
            Headers = [new("X-Anidada", "{{anidada}}"), new("X-Ilegible", "{{ilegible}}"), new("authorization", "a mano")],
            Body = new BodySpec(BodyType.Json, "{\"id\": {{id}}, \"clave\": \"{{clave}}\"}"),
            Auth = new AuthSpec(AuthType.Bearer, Token: "{{token}}"),
        };

        var preview = RequestPreview.Build(spec, null, Variables);

        Assert.Equal("https://api.example.com/pedidos/42?q=a%20b&k=***&falta={{nada}}", preview.Url);
        Assert.Equal(
            [
                "POST " + preview.Url, "X-Anidada: x-***", "X-Ilegible: ***", "Authorization: Bearer ***",
                "Content-Type: application/json; charset=utf-8", "", "{\"id\": 42, \"clave\": \"***\"}",
            ], Lines(preview));
    }

    // Una credencial se oculta aunque no venga de una variable secreta; si falta la variable, se ve cuál.
    [Theory]
    [InlineData("literal", "***")]
    [InlineData("{{publica}}", "***")]
    [InlineData("pre-{{nada}}", "{{nada}}")]
    [InlineData("", "")]
    public void Las_credenciales_nunca_se_ven(string value, string shown)
    {
        var header = new AuthSpec(AuthType.ApiKey, ApiKeyName: "X-Key", ApiKeyValue: value);
        var spec = RequestSpec.Empty with { Url = "{{baseUrl}}", Auth = AuthSpec.Inherit };

        Assert.Equal($"X-Key: {shown}".TrimEnd(), Lines(RequestPreview.Build(spec, null, Variables, header))[1]);
        Assert.Equal($"https://api.example.com?X-Key={shown}",
            RequestPreview.Build(spec, null, Variables, header with { ApiKeyIn = ApiKeyLocation.Query }).Url);
    }

    [Fact]
    public void Basic_no_muestra_usuario_ni_clave()
    {
        var spec = RequestSpec.Empty with { Url = "{{baseUrl}}", Auth = new AuthSpec(AuthType.Basic, Username: "ana", Password: "{{clave}}") };
        Assert.Equal("Authorization: Basic ***", Lines(RequestPreview.Build(spec, null, Variables))[1]);
    }

    [Fact]
    public void Aplica_lo_que_sobreescribe_el_sample()
    {
        var spec = RequestSpec.Empty with { Url = "{{baseUrl}}/a" };
        var preview = RequestPreview.Build(spec, SampleOverrides.Empty with { Url = "{{baseUrl}}/b/{{id}}" }, Variables);
        Assert.Equal("https://api.example.com/b/42", preview.Url);
    }
}
