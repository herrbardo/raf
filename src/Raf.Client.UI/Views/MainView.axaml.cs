using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Raf.Client.Services;
using Raf.Client.ViewModels;

namespace Raf.Client.Views;

public partial class MainView : UserControl
{
    public MainView()
    {
        InitializeComponent();
        HookTreeDrag();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not MainViewModel vm) return;
            var windows = vm.Services.Windows;
            vm.ShowEnvironments = e => windows.ShowDialogAsync(new EnvironmentsDialog { DataContext = e });
            vm.ShowConflicts = c => windows.ShowDialogAsync(new ConflictsDialog { DataContext = c });
            vm.ShowWorkspaceSettings = w => windows.ShowDialogAsync(new WorkspaceSettingsDialog { DataContext = w });
            vm.ShowAdmin = a => windows.ShowDialogAsync(new AdminDialog { DataContext = a });
            vm.ShowAppAuth = app => windows.ShowDialogAsync(new AppAuthDialog { DataContext = app });
            vm.ShowLogins = l => windows.ShowTool(LoginsDialog.ToolKey, () => new LoginsDialog { DataContext = l });
            vm.ShowProtoSets = p => windows.ShowDialogAsync(new ProtoSetsDialog { DataContext = p });
            vm.CopyToClipboard = text => TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(text) ?? Task.CompletedTask;
        };
    }

    private void OnNodeTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: TreeNodeViewModel node } && DataContext is MainViewModel vm) vm.Open(node);
    }

    /// <summary>
    /// El botón del medio sobre la pestaña de un request la cierra, como el botón de cerrar (Ticket-039). Solo las
    /// pestañas de este TabControl: las secciones de adentro (Headers, Body...) también son TabItem.
    /// </summary>
    private void OnDocumentsPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Middle || sender is not TabControl documents) return;
        var item = (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<TabItem>()
            .FirstOrDefault(t => ItemsControl.ItemsControlFromItemContainer(t) == documents);
        if (item?.DataContext is not EditorTabViewModel tab) return;

        e.Handled = true;
        tab.CloseCommand.Execute(null);
    }

    private void OnHistoryTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control { DataContext: HistoryRow row } && DataContext is MainViewModel vm) vm.OpenFromHistory(row);
    }
}
