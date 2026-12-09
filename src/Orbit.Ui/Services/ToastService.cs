namespace Orbit.Ui.Services;

public enum ToastTone
{
    Info,
    Success,
    Warning,
    Danger
}

public sealed record ToastMessage(string Text, ToastTone Tone, Guid Id)
{
    /// <summary>Set when the toast came from a validation response, so the form can highlight fields.</summary>
    public IReadOnlyDictionary<string, string[]>? FieldErrors { get; init; }
}

/// <summary>
/// One place for user-facing feedback. Pages raise a toast after a mutation; ToastHost renders
/// the queue, so no screen needs its own error banner.
/// </summary>
public sealed class ToastService
{
    private readonly List<ToastMessage> _items = [];

    public event Action? Changed;

    public IReadOnlyList<ToastMessage> Messages => _items;

    public void Success(string text) => Push(text, ToastTone.Success);

    public void Info(string text) => Push(text, ToastTone.Info);

    public void Warning(string text) => Push(text, ToastTone.Warning);

    public void Error(string text, IReadOnlyDictionary<string, string[]>? fieldErrors = null) =>
        Push(new ToastMessage(text, ToastTone.Danger, Guid.NewGuid()) { FieldErrors = fieldErrors });

    public ToastMessage Push(string text, ToastTone tone)
    {
        return Push(new ToastMessage(text, tone, Guid.NewGuid()));
    }

    public ToastMessage Push(ToastMessage message)
    {
        _items.Add(message);
        Changed?.Invoke();
        return message;
    }

    public void Dismiss(Guid id)
    {
        if (_items.RemoveAll(m => m.Id == id) == 0) return;
        Changed?.Invoke();
    }

    /// <summary>Errors and warnings stay until dismissed; anything else fades on its own.</summary>
    public int AutoHideMs(ToastMessage message) => message.Tone switch
    {
        ToastTone.Danger => 0,
        ToastTone.Warning => 7000,
        _ => 3500
    };
}
