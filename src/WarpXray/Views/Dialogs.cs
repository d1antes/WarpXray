using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WarpXray.Core;

namespace WarpXray.Views;

/// <summary>Диалоги в едином стиле: без XAML-файлов, собираются кодом.</summary>
public static class Dialogs
{
    public sealed class FieldSpec
    {
        public string Key { get; init; } = "";
        public string Label { get; init; } = "";
        public string Value { get; init; } = "";
        public string[]? Options { get; init; }
        public bool Multiline { get; init; }
        public double Height { get; init; } = 96;
    }

    public static string? AskText(Window owner, string title, string label, string initial = "",
        bool multiline = false, string? hint = null)
    {
        var box = new TextBox
        {
            Text = initial,
            Margin = new Thickness(0, 6, 0, 0),
            AcceptsReturn = multiline,
            TextWrapping = TextWrapping.Wrap,
            Height = multiline ? 120 : double.NaN,
            VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled
        };

        if (multiline) box.Style = Res<Style>("EditorBox");

        var window = CreateWindow(owner, title, 560);
        var panel = new StackPanel();
        panel.Children.Add(Label(label));
        panel.Children.Add(box);

        if (!string.IsNullOrWhiteSpace(hint))
        {
            panel.Children.Add(new TextBlock
            {
                Text = hint,
                Style = Res<Style>("Muted"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 0)
            });
        }

        window.Content = BuildShell(panel, window, box);
        window.Loaded += (_, _) => { box.Focus(); box.CaretIndex = box.Text.Length; };

        return window.ShowDialog() == true ? box.Text.Trim() : null;
    }

    public static Dictionary<string, string>? AskFields(Window owner, string title, string description,
        params FieldSpec[] fields)
    {
        var window = CreateWindow(owner, title, 600);
        var panel = new StackPanel();

        if (!string.IsNullOrWhiteSpace(description))
        {
            panel.Children.Add(new TextBlock
            {
                Text = description,
                Style = Res<Style>("Muted"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12)
            });
        }

        var inputs = new Dictionary<string, Control>();

        foreach (var field in fields)
        {
            panel.Children.Add(Label(field.Label));

            if (field.Options is { Length: > 0 })
            {
                var combo = new ComboBox
                {
                    ItemsSource = field.Options,
                    SelectedItem = field.Options.Contains(field.Value) ? field.Value : field.Options[0],
                    Margin = new Thickness(0, 6, 0, 12)
                };
                panel.Children.Add(combo);
                inputs[field.Key] = combo;
            }
            else
            {
                var box = new TextBox
                {
                    Text = field.Value,
                    Margin = new Thickness(0, 6, 0, 12),
                    AcceptsReturn = field.Multiline,
                    TextWrapping = TextWrapping.Wrap,
                    Height = field.Multiline ? field.Height : double.NaN,
                    VerticalScrollBarVisibility = field.Multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled
                };
                if (field.Multiline) box.Style = Res<Style>("EditorBox");
                panel.Children.Add(box);
                inputs[field.Key] = box;
            }
        }

        window.Content = BuildShell(panel, window, inputs.Values.FirstOrDefault());

        if (window.ShowDialog() != true) return null;

        var result = new Dictionary<string, string>();
        foreach (var (key, control) in inputs)
        {
            result[key] = control switch
            {
                TextBox textBox => textBox.Text.Trim(),
                ComboBox combo => combo.SelectedItem?.ToString() ?? "",
                _ => ""
            };
        }
        return result;
    }

    public static bool Confirm(Window owner, string title, string message, string okText = "Продолжить")
    {
        var window = CreateWindow(owner, title, 520);
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 18)
        });

        var ok = MakeButton(okText, "PrimaryButton");
        var cancel = MakeButton("Отмена", "GhostButton");
        ok.Click += (_, _) => { window.DialogResult = true; };
        cancel.Click += (_, _) => { window.DialogResult = false; };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(new Border { Width = 8 });
        buttons.Children.Add(ok);
        panel.Children.Add(buttons);

        window.Content = new Border
        {
            Style = Res<Style>("Card"),
            Padding = new Thickness(22),
            Child = panel
        };

        return window.ShowDialog() == true;
    }

    public static void ShowText(Window owner, string title, string text)
    {
        var window = CreateWindow(owner, title, 720, 560);
        var box = new TextBox
        {
            Text = text,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12.5
        };

        var close = MakeButton("Закрыть", "PrimaryButton");
        close.Click += (_, _) => { window.DialogResult = true; };

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.Children.Add(box);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        buttons.Children.Add(close);
        Grid.SetRow(buttons, 1);
        grid.Children.Add(buttons);

        window.Content = new Border { Style = Res<Style>("Card"), Padding = new Thickness(18), Child = grid };
        window.ShowDialog();
    }

    public static bool ConfirmDiff(Window owner, string title, string message, string oldText, string newText,
        string okText = "Применить")
    {
        var window = CreateWindow(owner, title, 900, 640);
        var panel = new Grid();
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition());
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        panel.Children.Add(new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        });

        var diff = DiffService.Compute(oldText, newText);
        var list = CreateDiffView(diff);
        var scroll = new ScrollViewer
        {
            Content = list,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 0, 0, 12)
        };
        Grid.SetRow(scroll, 1);
        panel.Children.Add(scroll);

        var ok = MakeButton(okText, "PrimaryButton");
        var cancel = MakeButton("Отмена", "GhostButton");
        ok.Click += (_, _) => { window.DialogResult = true; };
        cancel.Click += (_, _) => { window.DialogResult = false; };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(new Border { Width = 8 });
        buttons.Children.Add(ok);
        Grid.SetRow(buttons, 2);
        panel.Children.Add(buttons);

        window.Content = new Border { Style = Res<Style>("Card"), Padding = new Thickness(18), Child = panel };
        return window.ShowDialog() == true;
    }

    public static ListBox CreateDiffView(IEnumerable<DiffLine> lines)
    {
        var template = new DataTemplate();
        var factory = new FrameworkElementFactory(typeof(Border));
        factory.Name = "RowBorder";
        factory.SetValue(Border.PaddingProperty, new Thickness(6, 1, 6, 1));
        factory.SetValue(Border.BackgroundProperty, Brushes.Transparent);

        var grid = new FrameworkElementFactory(typeof(Grid));
        for (var i = 0; i < 4; i++)
        {
            var column = new FrameworkElementFactory(typeof(ColumnDefinition));
            column.SetValue(ColumnDefinition.WidthProperty,
                i is 0 or 1 ? new GridLength(44) : i == 2 ? new GridLength(18) : new GridLength(1, GridUnitType.Star));
            grid.AppendChild(column);
        }

        var left = new FrameworkElementFactory(typeof(TextBlock));
        left.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("LeftNoText"));
        left.SetValue(TextBlock.ForegroundProperty, new SolidColorBrush(Color.FromRgb(0x70, 0x7A, 0x8E)));
        left.SetValue(TextBlock.FontFamilyProperty, new FontFamily("Consolas"));
        left.SetValue(TextBlock.FontSizeProperty, 12.0);
        grid.AppendChild(left);

        var right = new FrameworkElementFactory(typeof(TextBlock));
        right.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("RightNoText"));
        right.SetValue(TextBlock.ForegroundProperty, new SolidColorBrush(Color.FromRgb(0x70, 0x7A, 0x8E)));
        right.SetValue(TextBlock.FontFamilyProperty, new FontFamily("Consolas"));
        right.SetValue(TextBlock.FontSizeProperty, 12.0);
        right.SetValue(Grid.ColumnProperty, 1);
        grid.AppendChild(right);

        var sign = new FrameworkElementFactory(typeof(TextBlock));
        sign.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Sign"));
        sign.SetValue(TextBlock.FontFamilyProperty, new FontFamily("Consolas"));
        sign.SetValue(TextBlock.FontSizeProperty, 12.0);
        sign.SetValue(Grid.ColumnProperty, 2);
        grid.AppendChild(sign);

        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.Name = "DiffText";
        text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Text"));
        text.SetValue(TextBlock.FontFamilyProperty, new FontFamily("Consolas"));
        text.SetValue(TextBlock.FontSizeProperty, 12.0);
        text.SetValue(TextBlock.ForegroundProperty, new SolidColorBrush(Color.FromRgb(0xE7, 0xEA, 0xF2)));
        text.SetValue(Grid.ColumnProperty, 3);
        grid.AppendChild(text);

        factory.AppendChild(grid);

        template.VisualTree = factory;
        template.Triggers.Add(MakeTrigger("Added", "#12291F", "#3ECF8E"));
        template.Triggers.Add(MakeTrigger("Removed", "#2A1B1F", "#FF6B6B"));

        return new ListBox
        {
            ItemsSource = lines.ToList(),
            ItemTemplate = template,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0)
        };
    }

    private static DataTrigger MakeTrigger(string kind, string background, string foreground)
    {
        var trigger = new DataTrigger
        {
            Binding = new System.Windows.Data.Binding("KindName"),
            Value = kind
        };

        trigger.Setters.Add(new Setter(Border.BackgroundProperty,
            new SolidColorBrush((Color)ColorConverter.ConvertFromString(background)))
        {
            TargetName = "RowBorder"
        });

        trigger.Setters.Add(new Setter(TextBlock.ForegroundProperty,
            new SolidColorBrush((Color)ColorConverter.ConvertFromString(foreground)))
        {
            TargetName = "DiffText"
        });

        return trigger;
    }

    private static Window CreateWindow(Window owner, string title, double width, double height = 0)
    {
        var window = new Window
        {
            Title = title,
            Width = width,
            Owner = owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = height > 0 ? ResizeMode.CanResize : ResizeMode.NoResize,
            SizeToContent = height > 0 ? SizeToContent.Manual : SizeToContent.Height,
            MinHeight = 140,
            Background = Res<Brush>("Bg") ?? Brushes.Black,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.SingleBorderWindow
        };

        if (height > 0) window.Height = height;
        return window;
    }

    private static Border BuildShell(UIElement content, Window window, Control? focus)
    {
        var ok = MakeButton("OK", "PrimaryButton");
        var cancel = MakeButton("Отмена", "GhostButton");
        ok.Click += (_, _) => { window.DialogResult = true; };
        cancel.Click += (_, _) => { window.DialogResult = false; };

        window.Loaded += (_, _) =>
        {
            window.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (focus is TextBox textBox)
                {
                    textBox.Focus();
                    textBox.CaretIndex = textBox.Text.Length;
                }
                else
                {
                    focus?.Focus();
                }
            }));
        };

        var root = new StackPanel();
        root.Children.Add(content);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 6, 0, 0)
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(new Border { Width = 8 });
        buttons.Children.Add(ok);
        root.Children.Add(buttons);

        return new Border
        {
            Style = Res<Style>("Card"),
            Padding = new Thickness(22),
            Child = root
        };
    }

    private static TextBlock Label(string text) => new()
    {
        Text = text,
        Style = Res<Style>("Muted"),
        TextWrapping = TextWrapping.Wrap
    };

    private static Button MakeButton(string text, string styleKey)
    {
        var button = new Button
        {
            Content = text,
            MinWidth = 96,
            Margin = new Thickness(0)
        };
        var style = Res<Style>(styleKey);
        if (style != null) button.Style = style;
        return button;
    }

    private static T? Res<T>(string key) where T : class
    {
        try { return Application.Current?.TryFindResource(key) as T; }
        catch { return null; }
    }
}