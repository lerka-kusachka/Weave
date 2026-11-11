using System.Text.RegularExpressions;

namespace Weave.Services;

/// Преобразует короткие текстовые обозначения в эмодзи при вводе названий полок.
/// Лица заменяем в начале строки, после пробела, пунктуации или эмодзи;
/// внутри обычных слов и чисел замена не происходит.
internal static class EmojiShortcuts
{
    private static readonly (string Text, string Emoji)[] Faces =
    [
        (":-)", "🙂"), (":)", "🙂"), ("(:", "🙂"),
        (":-(", "🙁"), (":(", "🙁"),
        (";-)", "😉"), (";)", "😉"),
        (":-D", "😃"), (":D", "😃"), ("xD", "😆"), ("XD", "😆"),
        (":-P", "😛"), (":P", "😛"), (":p", "😛"),
        (":-O", "😮"), (":O", "😮"), (":o", "😮"),
        (":'(", "😢"),
        (":*", "😘"), ("B)", "😎"), ("8)", "😎"), (":|", "😐")
    ];

    public static string Expand(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        text = text.Replace("</3", "💔", StringComparison.Ordinal)
                   .Replace("<3", "❤️", StringComparison.Ordinal);

        // Отдельные обозначения обрабатываем от длинных к коротким.
        foreach (var (shortcut, emoji) in Faces.OrderByDescending(item => item.Text.Length))
        {
            text = Regex.Replace(text,
                $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(shortcut)}(?=$|\s|[.,!?])",
                _ => emoji);
        }
        return text;
    }
}
