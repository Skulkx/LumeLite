namespace LumeLite.WPF.ViewModels;

/// <summary>
/// One transient message in the toast strip. Errors stay until dismissed; successes
/// are removed by <see cref="MainViewModel"/> after a few seconds.
/// </summary>
public sealed class NotificationViewModel
{
    public NotificationViewModel(string message, bool isError)
    {
        Message = message;
        IsError = isError;
    }

    public string Message { get; }
    public bool   IsError { get; }
}
