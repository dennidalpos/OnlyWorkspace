using System.Collections.Generic;
using System.Linq;

namespace OnlyWorkspace.Core.Models;

public sealed class ChatMessage
{
    public string Role { get; }
    public string Content { get; }
    internal Privacy.CloudRequestProof? CloudProof { get; }

    /// <summary>
    /// #69: the caller put attachment text in this message. An Extended cloud profile shows it in the masking preview
    /// before it leaves, whatever the prompt's format; the text itself is never searched for a marker.
    /// </summary>
    public bool CarriesAttachmentText { get; private set; }

    internal ChatMessage(string role, string content, Privacy.CloudRequestProof proof) : this(role, content) => CloudProof = proof;

    public ChatMessage(string role, string content)
    {
        Role = role ?? throw new System.ArgumentNullException(nameof(role));
        Content = content ?? string.Empty;
    }

    public static ChatMessage System(string content) => new("system", content);
    public static ChatMessage User(string content) => new("user", content);
    public static ChatMessage Assistant(string content) => new("assistant", content);

    /// <summary>
    /// The request with its user messages marked as carrying attachment text when <paramref name="carries"/> is true;
    /// otherwise the same messages. Typed-fact requests keep their proof and are never marked.
    /// </summary>
    public static List<ChatMessage> WithAttachmentText(IEnumerable<ChatMessage> messages, bool carries) =>
        messages.Select(m => carries && m.Role == "user" && !m.CarriesAttachmentText && m.CloudProof == null
            ? new ChatMessage(m.Role, m.Content) { CarriesAttachmentText = true }
            : m).ToList();
}
