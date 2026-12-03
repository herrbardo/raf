namespace Raf.Domain.Requests;

/// <summary>Par clave/valor usado en headers, query params y formularios.</summary>
public sealed record KeyValueItem(string Key, string Value, bool Enabled = true);

public enum BodyType { None, Json, Text, Xml, FormUrlEncoded }

public sealed record BodySpec(BodyType Type, string? Content = null, IReadOnlyList<KeyValueItem>? Form = null)
{
    public static BodySpec None { get; } = new(BodyType.None);
}

/// <summary><see cref="Inherit"/>: el request usa la autenticación de su App. Una App no puede tenerlo.</summary>
public enum AuthType { None, Bearer, Basic, ApiKey, Inherit }

public enum ApiKeyLocation { Header, Query }

public sealed record AuthSpec(
    AuthType Type,
    string? Token = null,
    string? Username = null,
    string? Password = null,
    string? ApiKeyName = null,
    string? ApiKeyValue = null,
    ApiKeyLocation ApiKeyIn = ApiKeyLocation.Header)
{
    public static AuthSpec None { get; } = new(AuthType.None);
    public static AuthSpec Inherit { get; } = new(AuthType.Inherit);
}

public enum ExtractionSource { Body, Header }

/// <summary>
/// Después de una respuesta 2xx, guarda en la variable de sesión <see cref="Variable"/> el valor que está en
/// <see cref="Path"/>: un JSON path o XPath si el origen es el body, o el nombre si es un header.
/// </summary>
public sealed record ResponseExtraction(string Variable, ExtractionSource Source, string Path, bool Enabled = true);

/// <summary>
/// Todo lo necesario para ejecutar una llamada HTTP o, si <see cref="Grpc"/> no es null, una llamada gRPC (Plan 10).
/// En gRPC se reusan los campos de HTTP: <see cref="Url"/> es la dirección del servidor, <see cref="Headers"/> la
/// metadata, <see cref="Body"/> el mensaje en JSON y <see cref="Auth"/> viaja como metadata; los query params no se usan.
/// Si <see cref="WebSocket"/> no es null es una conexión WebSocket (Ticket-036): <see cref="Url"/>, query, headers y
/// auth arman el handshake, y el body no se usa.
/// </summary>
public sealed record RequestSpec(
    string Method,
    string Url,
    IReadOnlyList<KeyValueItem> Headers,
    IReadOnlyList<KeyValueItem> QueryParams,
    BodySpec Body,
    AuthSpec Auth,
    IReadOnlyList<ResponseExtraction>? Extractions = null,
    GrpcSpec? Grpc = null,
    WebSocketSpec? WebSocket = null)
{
    public static RequestSpec Empty { get; } = new("GET", "", [], [], BodySpec.None, AuthSpec.None);

    /// <summary>Un request gRPC nuevo: sin método elegido, con mensaje vacío y la auth de la App.</summary>
    public static RequestSpec EmptyGrpc { get; } = new(
        GrpcSpec.MethodLabel, "", [], [], new BodySpec(BodyType.Json, "{}"), AuthSpec.Inherit, Grpc: GrpcSpec.Empty);

    /// <summary>Un WebSocket nuevo: sin mensajes preparados y con la auth de la App.</summary>
    public static RequestSpec EmptyWebSocket { get; } = new(
        WebSocketSpec.MethodLabel, "", [], [], BodySpec.None, AuthSpec.Inherit, WebSocket: WebSocketSpec.Empty);

    public bool IsGrpc => Grpc is not null;

    public bool IsWebSocket => WebSocket is not null;
}

/// <summary>
/// Una conexión WebSocket guardada: los mensajes preparados para mandar con un clic y los subprotocolos que se ofrecen
/// en el handshake. Lo que se manda y recibe en cada sesión no se guarda.
/// </summary>
public sealed record WebSocketSpec(IReadOnlyList<PreparedMessage> Messages, IReadOnlyList<string>? Subprotocols = null)
{
    /// <summary>Lo que va en <see cref="RequestSpec.Method"/>: el árbol y el historial lo muestran.</summary>
    public const string MethodLabel = "WS";

    public const int MaxMessages = 200;
    public const int MaxMessageLength = 1024 * 1024;

    public static WebSocketSpec Empty { get; } = new([]);
}

/// <summary>
/// Un mensaje de texto preparado para mandar con un clic en una conexión abierta (un WebSocket o una llamada gRPC con
/// streaming del cliente); puede tener <c>{{variables}}</c>, que se resuelven al mandarlo.
/// </summary>
public sealed record PreparedMessage(string Name, string Content);

/// <summary>
/// Un archivo de un conjunto de .proto. <see cref="Path"/> es la ruta con la que lo importan los demás
/// (<c>acme/users/v1/users.proto</c>), siempre con "/".
/// </summary>
public sealed record ProtoFile(string Path, string Content)
{
    public const int MaxFiles = 200;
    public const int MaxPathLength = 300;

    /// <summary>Tope de todo el conjunto: alcanza para contratos grandes sin cargar de más la sincronización.</summary>
    public const int MaxTotalLength = 4 * 1024 * 1024;

    /// <summary>Qué le falta a un conjunto para poder guardarse, o null si está bien.</summary>
    public static string? Problem(IReadOnlyList<ProtoFile>? files)
    {
        if (files is null) return "'files' es obligatorio.";
        if (files.Count > MaxFiles) return $"Como máximo {MaxFiles} archivos.";
        if (files.Any(f => f is null || string.IsNullOrWhiteSpace(f.Path) || f.Content is null))
            return "Cada archivo lleva path y content.";
        if (files.Any(f => f.Path.Length > MaxPathLength || f.Path.Contains('\\') || f.Path.StartsWith('/') || f.Path.Split('/').Contains("..")))
            return $"Las rutas van con \"/\", relativas y sin \"..\", de hasta {MaxPathLength} caracteres.";
        if (files.Select(f => f.Path).Distinct(StringComparer.Ordinal).Count() != files.Count) return "Hay rutas repetidas.";
        if (files.Sum(f => (long)f.Content.Length) > MaxTotalLength) return "El conjunto supera 4 MB.";
        return null;
    }
}

/// <summary>De dónde salen los servicios y mensajes: el server reflection del servidor o un conjunto de .proto.</summary>
public enum GrpcDescriptorSource { Reflection, ProtoSet }

/// <summary>
/// Qué método gRPC se llama. <see cref="Service"/> es el nombre completo (<c>paquete.Servicio</c>);
/// <see cref="ProtoSetId"/> se usa solo con <see cref="GrpcDescriptorSource.ProtoSet"/>. <see cref="Messages"/> son los
/// mensajes preparados de un método con streaming del cliente (el de una unaria o server streaming va en el body).
/// </summary>
public sealed record GrpcSpec(
    string Service,
    string Method,
    GrpcDescriptorSource Source = GrpcDescriptorSource.Reflection,
    Guid? ProtoSetId = null,
    IReadOnlyList<PreparedMessage>? Messages = null)
{
    /// <summary>Lo que va en <see cref="RequestSpec.Method"/> de un request gRPC: el árbol y el historial lo muestran.</summary>
    public const string MethodLabel = "GRPC";

    public static GrpcSpec Empty { get; } = new("", "");

    /// <summary>La ruta de la llamada: <c>/paquete.Servicio/Metodo</c>.</summary>
    public string Path => $"/{Service}/{Method}";

    public bool IsComplete => !string.IsNullOrWhiteSpace(Service) && !string.IsNullOrWhiteSpace(Method);
}

/// <summary>
/// Cómo se calcula cuándo vence el token: el <c>exp</c> del JWT, un campo del body de la respuesta (segundos como
/// <c>expires_in</c>, una fecha o un instante Unix), un tiempo fijo, o nunca (se renueva solo ante un 401).
/// </summary>
public enum TokenExpiry { JwtExp, ResponseField, Fixed, None }

/// <summary>
/// Login automático de una App: antes de un request que hereda la auth de la App, si no hay token o venció, se
/// ejecuta <see cref="Request"/> y el valor de <see cref="TokenPath"/> se guarda en la variable de sesión
/// <see cref="Variable"/>, que la auth de la App usa como <c>{{nombre}}</c>. <see cref="Enabled"/> en false lo
/// apaga sin perder la configuración.
/// </summary>
public sealed record AppLogin(
    bool Enabled,
    RequestSpec Request,
    ExtractionSource TokenSource,
    string TokenPath,
    string Variable,
    TokenExpiry Expiry = TokenExpiry.JwtExp,
    string? ExpiryPath = null,
    int? ExpiryMinutes = null)
{
    public const string DefaultVariable = "token";

    public static AppLogin Default { get; } = new(
        false, RequestSpec.Empty with { Method = "POST", Body = new BodySpec(BodyType.Json, "") },
        ExtractionSource.Body, "$.access_token", DefaultVariable);

    /// <summary>
    /// Un login con lo que manda <paramref name="request"/> (Ticket-048), con los cambios de <paramref name="sample"/>.
    /// Si el request extrae un valor de la respuesta, ese es el token; si no, queda la ruta por defecto, para revisarla.
    /// Nace encendido si está completo: ninguna App lo usa todavía, y apagado no se puede editar. Un login no puede
    /// heredar la auth: se copia la de la App (<paramref name="appAuth"/>), salvo Bearer, que es justamente el token que
    /// el login va a obtener.
    /// </summary>
    public static AppLogin FromRequest(RequestSpec request, SampleOverrides? sample = null, AuthSpec? appAuth = null)
    {
        var spec = sample is null ? request : SampleMerger.Merge(request, sample);
        var auth = spec.Auth.Type != AuthType.Inherit ? spec.Auth
            : appAuth is { Type: AuthType.Basic or AuthType.ApiKey } ? appAuth
            : AuthSpec.None;
        var login = Default with { Enabled = true, Request = spec with { Url = spec.Url.Trim(), Auth = auth, Extractions = null } };

        var token = spec.Extractions?.FirstOrDefault(e => e.Enabled && VariableNames.IsValid(e.Variable));
        if (token is not null) login = login with { TokenSource = token.Source, TokenPath = token.Path, Variable = token.Variable };
        return login.Problem() == AppLoginProblem.None ? login : login with { Enabled = false };
    }

    /// <summary>
    /// Qué le falta para poder guardarse. Apagado se acepta incompleto, salvo que herede la auth: el login de la
    /// App no tiene de dónde heredarla.
    /// </summary>
    public AppLoginProblem Problem()
    {
        if (Request is not { Headers: not null, QueryParams: not null, Body: not null, Auth: not null }) return AppLoginProblem.Incomplete;
        if (Request.Auth.Type == AuthType.Inherit) return AppLoginProblem.InheritAuth;
        if (!Enabled) return AppLoginProblem.None;
        if (string.IsNullOrWhiteSpace(Request.Method) || Request.Method.Length > 20) return AppLoginProblem.InvalidMethod;
        if (string.IsNullOrWhiteSpace(Request.Url)) return AppLoginProblem.MissingUrl;
        if (string.IsNullOrWhiteSpace(TokenPath)) return AppLoginProblem.MissingTokenPath;
        if (!VariableNames.IsValid(Variable)) return AppLoginProblem.InvalidVariable;
        return Expiry switch
        {
            TokenExpiry.ResponseField when string.IsNullOrWhiteSpace(ExpiryPath) => AppLoginProblem.MissingExpiryPath,
            TokenExpiry.Fixed when ExpiryMinutes is not > 0 => AppLoginProblem.InvalidExpiryMinutes,
            _ => AppLoginProblem.None,
        };
    }
}

public enum AppLoginProblem
{
    None, Incomplete, InheritAuth, InvalidMethod, MissingUrl, MissingTokenPath, InvalidVariable, MissingExpiryPath, InvalidExpiryMinutes,
}

public static class VariableNames
{
    /// <summary>Un nombre que se puede usar como <c>{{nombre}}</c>.</summary>
    public static bool IsValid(string? name) =>
        !string.IsNullOrEmpty(name) && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-');
}
