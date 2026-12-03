using System.Text;
using System.Text.RegularExpressions;
using Raf.Domain.Requests;

namespace Raf.Client.Core.Execution;

/// <summary>
/// Cómo queda un request con las variables reemplazadas, para mirarlo antes de enviarlo (Ticket-046). Los secretos van
/// como <c>***</c> y lo que no tiene valor queda como <c>{{nombre}}</c>. Es para leer: no se envía.
/// </summary>
public sealed partial record RequestPreview(string Url, string Text)
{
    public const string Mask = "***";

    public static RequestPreview Build(RequestSpec request, SampleOverrides? sample, VariableContext variables, AuthSpec? appAuth = null)
    {
        var spec = variables.CreateMaskedResolver().Resolve(RequestRunner.Effective(request, sample, appAuth));
        var query = spec.IsGrpc ? [] : spec.QueryParams.ToList();
        if (spec.Auth is { Type: AuthType.ApiKey, ApiKeyIn: ApiKeyLocation.Query, ApiKeyName: { Length: > 0 } queryName } && !spec.IsGrpc)
            query.Add(new KeyValueItem(queryName, Credential(spec.Auth.ApiKeyValue)));
        var url = Readable(RequestRunner.AppendQuery(spec.Url.Trim(), query));

        var text = new StringBuilder();
        text.Append(spec.Method.Trim().ToUpperInvariant()).Append(' ').AppendLine(url);
        if (spec.Grpc is { IsComplete: true } grpc) text.AppendLine(grpc.Path);

        // Como al enviar: la auth reemplaza a un header escrito a mano con el mismo nombre.
        var auth = AuthHeader(spec.Auth);
        foreach (var header in spec.Headers)
            if (!Same(header.Key, auth?.Key)) text.Append(header.Key.Trim()).Append(": ").AppendLine(header.Value);
        if (auth is { } a) text.Append(a.Key).Append(": ").AppendLine(a.Value);
        if (!spec.IsGrpc && ContentType(spec.Body.Type) is { } type && !spec.Headers.Any(h => Same(h.Key, "Content-Type")))
            text.Append("Content-Type: ").AppendLine(type);

        var body = spec.Body.Type == BodyType.FormUrlEncoded
            ? string.Join(Environment.NewLine, (spec.Body.Form ?? []).Select(f => $"{f.Key}={f.Value}"))
            : spec.Body.Content;
        if (!string.IsNullOrEmpty(body)) text.AppendLine().Append(body);
        return new RequestPreview(url, text.ToString().TrimEnd());
    }

    private static bool Same(string key, string? other) => key.Trim().Equals(other, StringComparison.OrdinalIgnoreCase);

    private static KeyValuePair<string, string>? AuthHeader(AuthSpec auth) => auth switch
    {
        { Type: AuthType.Bearer } => new("Authorization", $"Bearer {Credential(auth.Token)}"),
        { Type: AuthType.Basic } => new("Authorization", $"Basic {Credential($"{auth.Username}:{auth.Password}")}"),
        { Type: AuthType.ApiKey, ApiKeyIn: ApiKeyLocation.Header, ApiKeyName: { Length: > 0 } name } => new(name, Credential(auth.ApiKeyValue)),
        _ => null,
    };

    /// <summary>
    /// Una credencial nunca se muestra, aunque esté escrita sin variable o en una que no es secreta. Solo se ven las
    /// variables sin valor, para saber qué falta.
    /// </summary>
    private static string Credential(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var missing = string.Concat(Placeholder().Matches(value).Select(m => m.Value));
        return missing.Length > 0 ? missing : Mask;
    }

    /// <summary>En el query, la máscara y las variables sin valor se leen mejor sin escapar.</summary>
    private static string Readable(string url) => url
        .Replace(Uri.EscapeDataString(Mask), Mask, StringComparison.Ordinal)
        .Replace("%7B%7B", "{{", StringComparison.Ordinal)
        .Replace("%7D%7D", "}}", StringComparison.Ordinal);

    private static string? ContentType(BodyType type) => type switch
    {
        BodyType.Json => "application/json; charset=utf-8",
        BodyType.Text => "text/plain; charset=utf-8",
        BodyType.Xml => "application/xml; charset=utf-8",
        BodyType.FormUrlEncoded => "application/x-www-form-urlencoded",
        _ => null,
    };

    [GeneratedRegex(VariableResolver.PlaceholderPattern)]
    private static partial Regex Placeholder();
}
