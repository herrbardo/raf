using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Raf.Client.Core.Api;
using Raf.Client.Core.Diagnostics;
using Raf.Client.Core.Local;
using Raf.Client.Core.Mcp;
using Raf.Client.Core.Session;
using Raf.Client.Core.Sync;
using Raf.Client.Services;
using Raf.Contracts;

namespace Raf.Client.ViewModels;

/// <summary>Pantalla con una operación en curso y un mensaje de error.</summary>
public abstract partial class PageViewModel : ObservableObject
{
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _error;

    /// <summary>Dónde anotar los errores. Null si ya los anota otro (por ejemplo, el login lo anota la sesión).</summary>
    public EventLog? Events { get; init; }

    /// <summary>Cómo se nombra la pantalla en la consola de eventos.</summary>
    protected virtual string EventContext => Texts.Page_ContextApp;

    protected async Task GuardAsync(Func<Task> action)
    {
        IsBusy = true;
        Error = null;
        try
        {
            await action();
        }
        catch (ClientOutdatedException)
        {
            // El shell ya muestra la pantalla de actualización (ClientVersionHandler.Outdated).
        }
        catch (ApiException e)
        {
            Error = e.Message;
            var status = e.Status is { } code ? $" (HTTP {(int)code})" : "";
            Events?.Warning(EventCategory.App, string.Format(Texts.Page_ErrorIn, EventContext, status, e.Message), e.InnerException?.ToString());
        }
        finally
        {
            IsBusy = false;
        }
    }
}

/// <summary>Decide qué pantalla se muestra según el servidor y la sesión.</summary>
public sealed partial class ShellViewModel : ObservableObject
{
    private readonly ClientServices _services;
    private SyncSession? _sync;

    [ObservableProperty] private object? _page;

    private readonly McpConnection _mcp;

    public ShellViewModel(ClientServices services, IUpdateService updates, ClientVersionHandler version, McpConnection mcp)
    {
        _services = services;
        _mcp = mcp;
        Updates = updates;
        EventConsole = new EventConsoleViewModel(services.Events);
        _clientVersion = version.ClientVersion;
        services.Session.SessionExpired += () => Dispatcher.UIThread.Post(() =>
        {
            if (Page is not LoginViewModel and not UpdateRequiredViewModel) ShowLogin(Texts.Shell_SessionExpired);
        });
        version.Outdated += min =>
        {
            services.Events.Warning(EventCategory.Connection,
                string.Format(Texts.Shell_Outdated, min, version.ClientVersion));
            Dispatcher.UIThread.Post(() => ShowUpdateRequired(min));
        };
    }

    private readonly string _clientVersion;

    public IUpdateService Updates { get; }

    public IWindowService Windows => _services.Windows;

    public EventConsoleViewModel EventConsole { get; }

    /// <summary>Lo implementa la ventana principal, que abre la consola o la trae al frente.</summary>
    public Action? ShowEventConsole { get; set; }

    [RelayCommand]
    private void OpenEventConsole() => ShowEventConsole?.Invoke();

    [RelayCommand]
    private void RestartToUpdate() => Updates.ApplyAndRestart();

    /// <summary>Lo implementa la ventana principal, que abre las preferencias como diálogo.</summary>
    public Func<PreferencesViewModel, Task>? ShowPreferences { get; set; }

    [RelayCommand]
    private Task OpenPreferencesAsync() =>
        ShowPreferences?.Invoke(new PreferencesViewModel(_services.Settings, McpPreferences())) ?? Task.CompletedTask;

    /// <summary>La sección del MCP: solo en la app de escritorio y con sesión iniciada (Plan 12).</summary>
    private McpPreferencesViewModel? McpPreferences() =>
        ClientHost.Current.McpExecutable is { } exe && _services.Session is { User: not null, Server: { } server }
            ? new McpPreferencesViewModel(_mcp, _services.Api, _services.Settings, _services.Dialogs, server, exe)
            : null;

    /// <summary>Lo implementa la ventana principal, que abre "Acerca de" como diálogo.</summary>
    public Func<AboutViewModel, Task>? ShowAbout { get; set; }

    [RelayCommand]
    private Task OpenAboutAsync() => ShowAbout?.Invoke(new AboutViewModel(_clientVersion)) ?? Task.CompletedTask;

    /// <summary>El servidor ya no acepta esta versión: se deja de sincronizar y se ofrece actualizar.</summary>
    public void ShowUpdateRequired(string minVersion)
    {
        if (Page is UpdateRequiredViewModel) return;
        CloseSync();
        Page = new UpdateRequiredViewModel(this, Updates, _clientVersion, minVersion);
    }

    public MainViewModel? Main => Page as MainViewModel;

    public async Task StartAsync()
    {
        var server = ServerUrl.Normalize(_services.Settings.Current.ServerUrl);
        if (server is null)
        {
            ShowConnect();
            return;
        }

        _services.Session.SetServer(server);
        if (!_services.Session.TryRestore())
        {
            ShowLogin();
            return;
        }

        if (_services.Session.User is { MustChangePassword: true }) ShowForcedPasswordChange();
        else await EnterMainAsync();
    }

    public void ShowConnect()
    {
        CloseSync();
        Page = new ConnectViewModel(_services, this) { Events = _services.Events };
    }

    public void ShowLogin(string? message = null)
    {
        CloseSync();
        Page = new LoginViewModel(_services, this) { Error = message };
    }

    /// <summary>La caché sigue en disco: lo pendiente se envía la próxima vez que entre este usuario.</summary>
    private void CloseSync()
    {
        _services.Windows.CloseTool(Views.LoginsDialog.ToolKey); // es de la sesión que termina
        var sync = _sync;
        _sync = null;
        if (sync is not null) _ = sync.DisposeAsync().AsTask();
    }

    public void ShowForcedPasswordChange() =>
        Page = new ChangePasswordViewModel(_services, this, returnTo: null) { Events = _services.Events };

    public void ShowPasswordChange(MainViewModel returnTo) =>
        Page = new ChangePasswordViewModel(_services, this, returnTo) { Events = _services.Events };

    public void Show(object page) => Page = page;

    public async Task EnterMainAsync()
    {
        CloseSync();
        var session = _services.Session;
        var realtime = new RealtimeChangeSubscriber(
            session.Server!, async () => await session.GetAccessTokenAsync(), TimeProvider.System, TimeSpan.FromSeconds(30),
            o => o.Headers[RafHeaders.ClientVersion] = _clientVersion, _services.Events);
        var sync = await SyncSession.OpenAsync(
            Path.Combine(AppPaths.DataDirectory, "cache"), session.Server!, session.User!.Id,
            _services.Api, _services.Secure, realtime, _services.Events, ClientHost.Current.EncryptCache);
        _sync = sync;

        var main = new MainViewModel(_services with { Store = sync.Store }, this, sync);
        Page = main;
        await main.InitializeAsync();
    }

    partial void OnPageChanged(object? value) => OnPropertyChanged(nameof(Main));
}

/// <summary>Servidores guardados en este equipo: se agregan, editan, eliminan y se elige con cuál conectarse.</summary>
public sealed partial class ConnectViewModel : PageViewModel
{
    private readonly ClientServices _services;
    private readonly ShellViewModel _shell;
    private SavedServer? _editing;

    public ConnectViewModel(ClientServices services, ShellViewModel shell)
    {
        _services = services;
        _shell = shell;
        Reload();
        if (Servers.Count == 0) Add(); // la primera vez no hay nada que elegir
    }

    protected override string EventContext => Texts.Page_ContextConnect;

    public ShellViewModel Shell => _shell;

    public ObservableCollection<ServerItemViewModel> Servers { get; } = new();

    public bool HasServers => Servers.Count > 0;

    /// <summary>Formulario de alta o edición abierto, en lugar de la lista.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowList))]
    private bool _isFormOpen;

    public bool ShowList => !IsFormOpen;

    [ObservableProperty] private string? _formTitle;
    [ObservableProperty] private string? _formName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InsecureWarning))]
    private string? _formUrl;

    [ObservableProperty] private string? _formError;

    public bool InsecureWarning =>
        ServerUrl.Normalize(FormUrl) is { Scheme: "http", IsLoopback: false };

    // El error del formulario se refiere a lo que había escrito: al cambiarlo deja de valer.
    partial void OnFormUrlChanged(string? value) => FormError = null;

    private void Reload()
    {
        Servers.Clear();
        foreach (var server in _services.Settings.Current.Servers) Servers.Add(new ServerItemViewModel(server, this));
        OnPropertyChanged(nameof(HasServers));
    }

    [RelayCommand]
    private void Add() => OpenForm(null, Texts.ConnV_AddTitle);

    public void Edit(SavedServer server) => OpenForm(server, Texts.ConnV_EditTitle);

    private void OpenForm(SavedServer? server, string title)
    {
        _editing = server;
        FormTitle = title;
        FormName = server?.Name;
        FormUrl = server?.Url;
        FormError = null;
        Error = null;
        IsFormOpen = true;
    }

    [RelayCommand]
    private void CancelForm()
    {
        IsFormOpen = false;
        FormError = null;
    }

    [RelayCommand]
    private void SaveForm() => Save();

    [RelayCommand]
    private Task SaveAndConnectAsync() => Save() is { } server ? ConnectAsync(server) : Task.CompletedTask;

    private SavedServer? Save()
    {
        var result = default(ServerSaveResult);
        _services.Settings.Update(s => result = s.SaveServer(_editing, FormName, FormUrl));
        if (result.Server is null)
        {
            FormError = result.Error == ServerSaveError.Duplicate ? Texts.ConnV_Duplicate : Texts.Connect_InvalidUrl;
            return null;
        }

        IsFormOpen = false;
        FormError = null;
        Reload();
        return result.Server;
    }

    public async Task DeleteAsync(SavedServer server)
    {
        if (!await _services.Dialogs.ConfirmAsync(Texts.ConnV_DeleteTitle,
                string.Format(Texts.ConnV_DeleteMessage, server.Title), Texts.V_Delete))
            return;

        _services.Settings.Update(s => s.RemoveServer(server));
        Error = null;
        Reload();
        if (Servers.Count == 0) Add();
    }

    public Task ConnectAsync(SavedServer server) => GuardAsync(async () =>
    {
        var uri = new Uri(server.Url);
        await _services.Api.CheckServerAsync(uri);
        _services.Session.SetServer(uri);
        _services.Settings.Update(s => s.ServerUrl = server.Url);
        _shell.ShowLogin();
    });
}

/// <summary>Una fila de la lista de servidores.</summary>
public sealed partial class ServerItemViewModel(SavedServer server, ConnectViewModel owner)
{
    public ConnectViewModel Owner => owner;

    public string Title => server.Title;

    /// <summary>La URL debajo del nombre; si no tiene nombre, el título ya es la URL.</summary>
    public string? Subtitle => server.Name is null ? null : server.Url;

    [RelayCommand]
    private Task ConnectAsync() => owner.ConnectAsync(server);

    [RelayCommand]
    private void Edit() => owner.Edit(server);

    [RelayCommand]
    private Task DeleteAsync() => owner.DeleteAsync(server);
}

public sealed partial class LoginViewModel(ClientServices services, ShellViewModel shell) : PageViewModel
{
    [ObservableProperty] private string? _email = services.Settings.Current.LastEmail;
    [ObservableProperty] private string? _password;

    public string? ServerText => services.Session.Server?.ToString();

    public ShellViewModel Shell => shell;

    [RelayCommand]
    private Task LoginAsync() => GuardAsync(async () =>
    {
        if (string.IsNullOrWhiteSpace(Email) || string.IsNullOrEmpty(Password))
        {
            Error = Texts.Login_Missing;
            return;
        }

        var user = await services.Session.LoginAsync(Email.Trim(), Password);
        services.Settings.Update(s => s.LastEmail = user.Email);
        Password = null;

        if (user.MustChangePassword) shell.ShowForcedPasswordChange();
        else await shell.EnterMainAsync();
    });

    [RelayCommand]
    private void ChangeServer() => shell.ShowConnect();
}

public sealed partial class ChangePasswordViewModel(
    ClientServices services, ShellViewModel shell, MainViewModel? returnTo) : PageViewModel
{
    [ObservableProperty] private string? _current;
    [ObservableProperty] private string? _next;
    [ObservableProperty] private string? _repeat;

    public bool IsForced => returnTo is null;

    protected override string EventContext => Texts.Page_ContextChangePassword;

    public string Heading => IsForced ? Texts.Password_HeadingForced : Texts.Password_Heading;

    public string Intro => IsForced
        ? Texts.Password_IntroForced
        : Texts.Password_Intro;

    [RelayCommand]
    private Task SaveAsync() => GuardAsync(async () =>
    {
        if (string.IsNullOrEmpty(Current) || string.IsNullOrEmpty(Next))
        {
            Error = Texts.Password_MissingFields;
            return;
        }
        if (Next != Repeat)
        {
            Error = Texts.Password_Mismatch;
            return;
        }

        await services.Api.ChangePasswordAsync(Current, Next);
        if (returnTo is not null) shell.Show(returnTo);
        else await shell.EnterMainAsync();
    });

    [RelayCommand]
    private async Task CancelAsync()
    {
        if (returnTo is not null)
        {
            shell.Show(returnTo);
            return;
        }
        await services.Session.LogoutAsync();
        shell.ShowLogin();
    }
}
