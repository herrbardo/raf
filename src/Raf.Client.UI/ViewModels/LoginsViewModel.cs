using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Raf.Client.Controls;
using Raf.Client.Core.Api;
using Raf.Client.Core.Execution;
using Raf.Client.Core.Sync;
using Raf.Client.Core.Workspaces;
using Raf.Client.Services;
using Raf.Contracts;
using Raf.Domain.Requests;

namespace Raf.Client.ViewModels;

/// <summary>Un login de la lista, con su editor; los cambios quedan en el editor hasta guardar.</summary>
public sealed partial class LoginItemViewModel : ObservableObject
{
    [ObservableProperty] private string _name;
    [ObservableProperty] private LoginDto _saved;

    /// <summary>Las Apps que usan este login.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsedByText))]
    private IReadOnlyList<string> _usedBy;

    /// <summary>Cómo salió la última prueba (Ticket-050); null si no se probó.</summary>
    [ObservableProperty] private string? _testMessage;
    [ObservableProperty] private bool _testFailed;

    /// <summary>Los avisos y errores de la prueba, por ejemplo el inicio de la respuesta.</summary>
    [ObservableProperty] private string? _testDetail;

    public LoginItemViewModel(LoginDto saved, bool canEdit, IReadOnlyList<string> usedBy)
    {
        _saved = saved;
        _name = saved.Name;
        Editor = new AutoLoginEditorViewModel(saved.Config, canEdit);
        _usedBy = usedBy;
    }

    public AutoLoginEditorViewModel Editor { get; }

    public string UsedByText => UsedBy.Count == 0 ? Texts.LoginsW_Unused : string.Format(Texts.LoginsW_UsedBy, string.Join(", ", UsedBy));

    public bool HasChanges => Editor.DiffersFrom(Saved.Config);
}

/// <summary>
/// Los logins compartidos del workspace (Plan 08, etapa 4): las Apps eligen uno para obtener el token. La ventana no es
/// modal (Ticket-049): avisa lo que guarda con <see cref="Changed"/> y sigue los cambios de afuera con <see cref="LoadAsync"/>.
/// </summary>
public sealed partial class LoginsViewModel(
    ClientServices services, Guid workspaceId, bool canEdit, VariableLookup? lookup, Func<VariableContext> variables) : ObservableObject
{
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RenameCommand), nameof(DuplicateCommand), nameof(DeleteCommand), nameof(TestCommand))]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private LoginItemViewModel? _selected;

    [ObservableProperty] private string? _error;

    /// <summary>Resultado del último guardado; se borra con la próxima acción.</summary>
    [ObservableProperty] private string? _savedMessage;

    [ObservableProperty] private bool _isBusy;

    public bool CanEdit { get; } = canEdit;
    public IDialogs Dialogs => services.Dialogs;

    /// <summary>Las variables vigentes, para resaltar y completar <c>{{variables}}</c> en el editor.</summary>
    public VariableLookup? Lookup { get; } = lookup;

    public ObservableCollection<LoginItemViewModel> Items { get; } = [];
    public bool HasSelection => Selected is not null;

    /// <summary>Si quedó algún login sin guardar.</summary>
    public bool HasChanges => Items.Any(i => i.HasChanges);

    /// <summary>Se guardó, creó o eliminó un login.</summary>
    public event Action? Changed;

    /// <summary>Se cerró la ventana.</summary>
    public event Action? Closed;

    public void OnClosed() => Closed?.Invoke();

    /// <summary>
    /// Lee los logins guardados y actualiza la lista sin rehacer lo que no cambió, para no interrumpir a quien escribe.
    /// Un login con cambios sin guardar se conserva: si cambió afuera, el conflicto se detecta al guardar.
    /// </summary>
    public async Task LoadAsync(Guid? selectedId = null)
    {
        var logins = await services.Store.GetLoginsAsync(workspaceId);
        var apps = await services.Store.GetAppsAsync(workspaceId);
        var selected = selectedId ?? Selected?.Saved.Id;

        var ids = logins.Select(l => l.Id).ToHashSet();
        foreach (var gone in Items.Where(i => !ids.Contains(i.Saved.Id) && !i.HasChanges).ToList()) Items.Remove(gone);

        for (var i = 0; i < logins.Count; i++)
        {
            var login = logins[i];
            var users = UsersOf(apps, login.Id);
            var item = Items.FirstOrDefault(x => x.Saved.Id == login.Id);
            if (item is null)
            {
                Items.Insert(i, new LoginItemViewModel(login, CanEdit, users));
                continue;
            }

            var index = Items.IndexOf(item);
            if (index != i) Items.Move(index, i);
            if (SyncContent.Same(item.Saved, login)) item.Saved = login; // puede traer otra versión
            else if (!item.HasChanges)
            {
                Items[i] = new LoginItemViewModel(login, CanEdit, users);
                continue;
            }
            if (!item.UsedBy.SequenceEqual(users)) item.UsedBy = users;
        }

        Selected = Items.FirstOrDefault(i => i.Saved.Id == selected) ?? Items.FirstOrDefault();
    }

    private static List<string> UsersOf(IReadOnlyList<AppDto> apps, Guid loginId) =>
        apps.Where(a => a.LoginId == loginId).Select(a => a.Name).ToList();

    private async Task GuardAsync(Func<Task> action)
    {
        IsBusy = true;
        Error = null;
        SavedMessage = null;
        try
        {
            await action();
        }
        catch (ApiException e)
        {
            Error = e.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>El login nuevo nace apagado, así se puede guardar antes de completarlo.</summary>
    [RelayCommand]
    private Task AddAsync() => GuardAsync(async () =>
    {
        var name = await Dialogs.PromptAsync(Texts.LoginsW_NewTitle, Texts.Main_Name);
        if (name is null) return;
        var dto = await services.Store.CreateLoginAsync(workspaceId, new CreateLoginRequest(name, AppLogin.Default));
        await LoadAsync(dto.Id);
        Changed?.Invoke();
    });

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task RenameAsync() => GuardAsync(async () =>
    {
        var item = Selected!;
        var name = await Dialogs.PromptAsync(Texts.LoginsW_RenameTitle, Texts.Main_Name, item.Name);
        if (name is null) return;
        item.Saved = await services.Store.UpdateLoginAsync(
            workspaceId, item.Saved.Id, new UpdateLoginRequest(name, item.Saved.Config, item.Saved.Version));
        item.Name = item.Saved.Name;
        Changed?.Invoke();
    });

    /// <summary>Copia lo guardado del login, no lo que esté sin guardar en el editor. La copia no la usa ninguna App.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task DuplicateAsync() => GuardAsync(async () =>
    {
        var source = Selected!.Saved;
        var name = DuplicateName.Next(source.Name, Items.Select(i => i.Name));
        var dto = await new WorkspaceDuplicator(services.Store, workspaceId).DuplicateLoginAsync(source, name);
        await LoadAsync(dto.Id);
        Changed?.Invoke();
    });

    /// <summary>También lo usa Supr en la lista, que no se oculta como el botón para quien solo puede ver.</summary>
    private bool CanDelete => CanEdit && HasSelection;

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private Task DeleteAsync() => GuardAsync(async () =>
    {
        await LoadAsync(); // mientras la ventana está abierta, una App pudo empezar o dejar de usarlo
        if (Selected is not { } item) return;
        if (item.UsedBy.Count > 0)
        {
            Error = string.Format(Texts.LoginsW_InUse, item.Name, string.Join(", ", item.UsedBy));
            return;
        }
        if (!await Dialogs.ConfirmAsync(Texts.Main_Delete, string.Format(Texts.LoginsW_DeleteMessage, item.Name), Texts.Main_Delete))
            return;
        await services.Store.DeleteLoginAsync(workspaceId, item.Saved.Id);
        Items.Remove(item);
        Selected = Items.FirstOrDefault();
        Changed?.Invoke();
    });

    /// <summary>
    /// Ejecuta el login con lo que está en el editor y las variables vigentes (Ticket-050). El token no se guarda: puede
    /// compartir la variable con otro login que se está usando.
    /// </summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task TestAsync()
    {
        var item = Selected!;
        item.TestMessage = item.TestDetail = null;
        item.TestFailed = false;

        var config = item.Editor.ToLogin() with { Enabled = true }; // apagado también se puede probar
        if (config.Problem() is var problem and not AppLoginProblem.None)
        {
            item.TestFailed = true;
            item.TestMessage = AppLoginTexts.Describe(problem);
            return;
        }

        var options = new RunOptions(TimeSpan.FromSeconds(services.Settings.Current.DefaultTimeoutSeconds));
        var result = await services.Runner.TestLoginAsync(config, variables(), options);
        item.TestFailed = result.Error is not null;
        item.TestMessage = result.Error ?? Texts.LoginsW_TestOk + " " + (result.Token?.ExpiresAt is { } at
            ? string.Format(CoreTexts.Login_ExpiresAt, at.ToLocalTime().ToString("g"))
            : CoreTexts.Login_NoExpiry);
        // El error ya está en el mensaje: de ese evento interesa solo el detalle.
        var lines = result.Events.SelectMany(e => new[] { e.Title == result.Error ? null : e.Title, e.Detail })
            .Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
        item.TestDetail = lines.Count == 0 ? null : string.Join(Environment.NewLine, lines);
    }

    /// <summary>Guarda todos los logins editados. Si a uno le falta algo, lo selecciona y muestra el motivo.</summary>
    [RelayCommand]
    private Task SaveAsync() => GuardAsync(async () =>
    {
        var changed = Items.Where(i => i.HasChanges).ToList();
        if (changed.Count == 0)
        {
            SavedMessage = Texts.Env_NoChanges;
            return;
        }

        foreach (var item in changed)
        {
            if (item.Editor.Problem() is { } problem)
            {
                Selected = item;
                Error = string.Format(Texts.LoginsW_Incomplete, item.Name, problem);
                return;
            }
        }

        foreach (var item in changed)
            item.Saved = await services.Store.UpdateLoginAsync(
                workspaceId, item.Saved.Id, new UpdateLoginRequest(item.Name, item.Editor.ToLogin(), item.Saved.Version));

        Changed?.Invoke();
        SavedMessage = changed.Count == 1 ? Texts.Env_SavedOne : string.Format(Texts.Env_SavedMany, changed.Count);
    });
}
