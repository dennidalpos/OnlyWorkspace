namespace OnlyWorkspace.Tests;

/// <summary>
/// WinForms tests create forms on their own STA threads; run in parallel they can starve each other's
/// message loops past the per-test timeout, so they share one sequential collection.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class WinFormsCollection
{
    public const string Name = "WinForms";
}

/// <summary>
/// A UI test thread drives its forms with Application.DoEvents and no message loop: on its return WinForms swaps its
/// context for a plain one, every await then resumes on the thread pool and the form is touched from there (#65:
/// «Dispose() cannot be called while doing CreateHandle()» on CI, a hang locally). The app runs its forms inside
/// Application.Run, which keeps the context; this keeps it on the test thread too.
/// </summary>
internal static class UiTestThread
{
    /// <summary>Call first on the STA thread, before any control exists.</summary>
    public static void KeepWinFormsContext()
    {
        WindowsFormsSynchronizationContext.AutoInstall = false;
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
    }
}
