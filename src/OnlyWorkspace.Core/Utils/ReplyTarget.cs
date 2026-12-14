using System;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.Core.Utils;

/// <summary>
/// #58: a reply drafted for one email must not land in a reply being written to another. The open reply names the
/// message it answers (In-Reply-To); when that and the source's Message-ID are both known and differ, it is another email.
/// </summary>
public static class ReplyTarget
{
    public static string OtherEmailMessage =>
        L.T("La risposta aperta in Outlook è per un'altra email: la bozza non è stata inserita. Chiudi quella risposta o selezionala dall'email giusta, poi riprova.", "The reply open in Outlook is for another email: the draft was not inserted. Close that reply or select it from the right email, then try again.");

    public static bool IsAnotherEmail(string? inReplyTo, string? sourceMessageId)
    {
        string open = Normalize(inReplyTo), source = Normalize(sourceMessageId);
        return open.Length > 0 && source.Length > 0 && !string.Equals(open, source, StringComparison.OrdinalIgnoreCase);
    }

    private static string Normalize(string? id) => (id ?? string.Empty).Trim().Trim('<', '>').Trim();
}

/// <summary>The draft was not inserted because the open reply answers another email.</summary>
public sealed class ReplyTargetMismatchException : InvalidOperationException
{
    public ReplyTargetMismatchException() : base(ReplyTarget.OtherEmailMessage) { }
}
