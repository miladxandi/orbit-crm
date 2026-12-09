namespace Orbit.Ui.Services;

/// <summary>A pending yes/no question shown by ConfirmHost.</summary>
public sealed record ConfirmRequest(
    string Title,
    string Body,
    string OkText,
    string CancelText,
    bool Destructive,
    TaskCompletionSource<bool> Result);

/// <summary>
/// One confirm dialog for the whole app: pages await an answer instead of carrying modal state,
/// and the browser's native confirm() is never used because it cannot be styled or read in Persian.
/// </summary>
public sealed class ConfirmService
{
    public event Action? Changed;

    public ConfirmRequest? Current { get; private set; }

    public Task<bool> ConfirmAsync(string title, string body, string okText = "تأیید",
        string cancelText = "انصراف", bool destructive = true)
    {
        Current?.Result.TrySetResult(false);

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Current = new ConfirmRequest(title, body, okText, cancelText, destructive, tcs);
        Changed?.Invoke();
        return tcs.Task;
    }

    public void Resolve(bool accepted)
    {
        var request = Current;
        Current = null;
        request?.Result.TrySetResult(accepted);
        Changed?.Invoke();
    }
}
