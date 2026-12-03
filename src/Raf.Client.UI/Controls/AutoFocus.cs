using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Raf.Client.Controls;

/// <summary>
/// Pone el foco en un campo cuando <c>When</c> pasa a true, por ejemplo al agregar una fila o al abrir un formulario
/// (Ticket-047). Espera a que el campo esté cargado: antes de eso, pedir el foco no hace nada. Después vuelve a false,
/// así al mostrar de nuevo la vista no lo toma otra vez; con un binding que no es solo del foco, usar Mode=OneWay.
/// </summary>
public static class AutoFocus
{
    public static readonly AttachedProperty<bool> WhenProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("When", typeof(AutoFocus), defaultBindingMode: BindingMode.TwoWay);

    static AutoFocus()
    {
        WhenProperty.Changed.AddClassHandler<Control>((control, e) =>
        {
            if (!e.GetNewValue<bool>()) return;
            if (control.IsLoaded) Post(control);
            else control.Loaded += OnLoaded;
        });
    }

    public static bool GetWhen(Control control) => control.GetValue(WhenProperty);

    public static void SetWhen(Control control, bool value) => control.SetValue(WhenProperty, value);

    private static void OnLoaded(object? sender, RoutedEventArgs e)
    {
        var control = (Control)sender!;
        control.Loaded -= OnLoaded;
        Post(control);
    }

    /// <summary>Después del layout: un formulario que recién se muestra todavía no puede recibir el foco.</summary>
    private static void Post(Control control) => Dispatcher.UIThread.Post(() =>
    {
        if (!GetWhen(control)) return;
        control.SetCurrentValue(WhenProperty, false);
        control.BringIntoView();
        // En un TextField el que recibe el teclado es el área de texto, no el editor.
        InputElement target = control is TextField field ? field.TextArea : control;
        target.Focus(); // sin NavigationMethod.Tab: el recuadro de foco taparía el texto del TextField
        (control as TextBox)?.SelectAll();
    }, DispatcherPriority.Loaded);
}
