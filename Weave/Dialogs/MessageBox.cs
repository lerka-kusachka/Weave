using System.Windows;
using Weave.Dialogs;

namespace Weave;

/// Замена стандартного System.Windows.MessageBox: все сообщения программы показываются в её собственном стиле.
/// Класс лежит в пространстве имён Weave, поэтому у кода внутри Weave.* он имеет приоритет над системным,
/// и существующие вызовы MessageBox.Show(...) менять не нужно.
internal static class MessageBox
{
    public static MessageBoxResult Show(Window? owner, string text, string caption,
                                        MessageBoxButton buttons, MessageBoxImage image) =>
        AppDialog.Show(owner, text, caption, buttons, image);

    public static MessageBoxResult Show(string text, string caption,
                                        MessageBoxButton buttons, MessageBoxImage image) =>
        AppDialog.Show(null, text, caption, buttons, image);
}
