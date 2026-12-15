using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace ErpPrintInterceptor;

public partial class FileNameTokenEditor : UserControl
{
    private const string TokenDragFormat = "ErpPrintInterceptor.FileNameField";
    private InlineUIContainer? dragging;

    public FileNameTokenEditor()
    {
        InitializeComponent();
        DataObject.AddPastingHandler(Editor, OnPaste);
        Editor.CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, (_, _) => CopySelection(false)));
        Editor.CommandBindings.Add(new CommandBinding(ApplicationCommands.Cut, (_, _) => CopySelection(true)));
    }

    internal event Action? TemplateChanged;

    internal string TemplateText => ReadText(Editor.Document.ContentStart, Editor.Document.ContentEnd);

    internal void LoadTemplate(string? template)
    {
        Edit(() =>
        {
            Editor.Document.Blocks.Clear();
            var paragraph = new Paragraph { Margin = new Thickness(0) };
            Editor.Document.Blocks.Add(paragraph);
            Editor.CaretPosition = InsertTemplate(paragraph.ContentStart, template ?? "");
        });
    }

    internal void InsertAtSelection(string text)
    {
        Editor.Focus();
        Edit(() =>
        {
            Editor.Selection.Text = "";
            Editor.CaretPosition = InsertTemplate(Editor.Selection.Start, text);
        });
    }

    private TextPointer InsertTemplate(TextPointer position, string text)
    {
        text = text.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');
        var start = 0;
        foreach (Match field in Regex.Matches(text, @"\{[^{}]+\}"))
        {
            if (!ExportFileNaming.Fields.Contains(field.Value))
                continue;

            if (field.Index > start)
                position = new Run(text[start..field.Index], position).ElementEnd;
            position = InsertChip(position, field.Value).ElementEnd;
            start = field.Index + field.Length;
        }
        if (start < text.Length)
            position = new Run(text[start..], position).ElementEnd;
        return position.GetInsertionPosition(LogicalDirection.Backward);
    }

    private InlineUIContainer InsertChip(TextPointer position, string field)
    {
        var label = new TextBlock
        {
            Text = field[1..^1], FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)FindResource("AccentBrush"), Margin = new Thickness(8, 0, 3, 0), Cursor = Cursors.SizeAll,
            ToolTip = "拖曳調整欄位位置"
        };
        var remove = new Button { Content = "×", Style = (Style)FindResource("RemoveFieldButton") };
        AutomationProperties.SetName(remove, $"移除{label.Text}");

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(label);
        row.Children.Add(remove);
        var visual = new Border
        {
            Background = (Brush)FindResource("TintBrush"), CornerRadius = new CornerRadius(11),
            Margin = new Thickness(2, 1, 2, 1), Padding = new Thickness(0, 0, 2, 0), Child = row
        };
        var chip = new InlineUIContainer(visual, position) { Tag = field, BaselineAlignment = BaselineAlignment.Center };
        remove.Click += (_, _) => RemoveChip(chip);

        Point? press = null;
        label.PreviewMouseLeftButtonDown += (_, args) => press = args.GetPosition(Editor);
        label.PreviewMouseLeftButtonUp += (_, _) => press = null;
        label.PreviewMouseMove += (_, args) =>
        {
            if (press is not { } start || args.LeftButton != MouseButtonState.Pressed)
                return;

            var distance = args.GetPosition(Editor) - start;
            if (Math.Abs(distance.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(distance.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;

            press = null;
            dragging = chip;
            try
            {
                DragDrop.DoDragDrop(label, new DataObject(TokenDragFormat, field), DragDropEffects.Move);
            }
            finally
            {
                dragging = null;
            }
        };

        return chip;
    }

    private void RemoveChip(InlineUIContainer chip)
    {
        Editor.Focus();
        Edit(() =>
        {
            var start = chip.ElementStart;
            new TextRange(start, chip.ElementEnd).Text = "";
            Editor.CaretPosition = start.GetInsertionPosition(LogicalDirection.Backward);
        });
    }

    internal bool MoveChip(InlineUIContainer source, TextPointer target)
    {
        if (source.Tag is not string field ||
            target.CompareTo(source.ElementStart) >= 0 && target.CompareTo(source.ElementEnd) <= 0)
            return false;

        Edit(() =>
        {
            new TextRange(source.ElementStart, source.ElementEnd).Text = "";
            Editor.CaretPosition = InsertChip(target, field).ElementEnd.GetInsertionPosition(LogicalDirection.Backward);
        });
        return true;
    }

    private void OnDragOver(object sender, DragEventArgs args)
    {
        args.Effects = dragging is not null && args.Data.GetDataPresent(TokenDragFormat, false)
            ? DragDropEffects.Move
            : DragDropEffects.None;
        args.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs args)
    {
        args.Handled = true;
        args.Effects = DragDropEffects.None;
        if (dragging is { } chip && args.Data.GetDataPresent(TokenDragFormat, false) &&
            Editor.GetPositionFromPoint(args.GetPosition(Editor), snapToText: true) is { } target &&
            MoveChip(chip, target))
            args.Effects = DragDropEffects.Move;
    }

    private void OnTextInput(object sender, TextCompositionEventArgs args)
    {
        if (args.Text is not ("{" or "｛" or "/"))
            return;

        args.Handled = true;
        var caret = Editor.CaretPosition.GetCharacterRect(LogicalDirection.Forward);
        var options = new ContextMenu
        {
            PlacementTarget = Editor,
            Placement = caret.IsEmpty ? PlacementMode.Bottom : PlacementMode.RelativePoint,
            HorizontalOffset = caret.IsEmpty ? 0 : caret.Left,
            VerticalOffset = caret.IsEmpty ? 0 : caret.Bottom
        };
        foreach (var field in ExportFileNaming.Fields)
        {
            var item = new MenuItem { Header = field[1..^1] };
            item.Click += (_, _) => InsertAtSelection(field);
            options.Items.Add(item);
        }
        options.IsOpen = true;
    }

    private void OnPaste(object sender, DataObjectPastingEventArgs args)
    {
        args.CancelCommand();
        if (args.SourceDataObject.GetData(DataFormats.UnicodeText) is string text)
            InsertAtSelection(text);
    }

    private void CopySelection(bool cut)
    {
        var text = ReadText(Editor.Selection.Start, Editor.Selection.End);
        if (text.Length == 0)
            return;

        try
        {
            Clipboard.SetText(text);
        }
        catch (ExternalException)
        {
            return;
        }

        if (cut)
            Editor.Selection.Text = "";
    }

    private static string ReadText(TextPointer start, TextPointer end)
    {
        var result = new StringBuilder();
        for (TextPointer? cursor = start; cursor is not null && cursor.CompareTo(end) < 0;)
        {
            if (cursor.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.Text)
            {
                var run = cursor.GetTextInRun(LogicalDirection.Forward);
                var count = Math.Min(run.Length, cursor.GetOffsetToPosition(end));
                result.Append(run.AsSpan(0, count));
                cursor = cursor.GetPositionAtOffset(count);
            }
            else if (cursor.GetAdjacentElement(LogicalDirection.Forward) is InlineUIContainer { Tag: string field } chip &&
                     cursor.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.ElementStart)
            {
                result.Append(field);
                cursor = chip.ElementEnd;
            }
            else
                cursor = cursor.GetNextContextPosition(LogicalDirection.Forward);
        }
        return result.ToString();
    }

    private void Edit(Action update)
    {
        Editor.BeginChange();
        try
        {
            update();
        }
        finally
        {
            Editor.EndChange();
        }
    }

    private void OnTextChanged(object sender, TextChangedEventArgs args) => TemplateChanged?.Invoke();
}
