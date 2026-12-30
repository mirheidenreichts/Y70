using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;

namespace Y70Panel;

/// <summary>Gemeinsame Bausteine und Zahlenformate aller Seiten.</summary>
public static class Ui
{
    public const double Edge = 36;                   // Seitenrand
    public static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");

    // Schaltfläche ohne Windows-Standardoptik
    static readonly ControlTemplate Flat = (ControlTemplate)XamlReader.Parse(
        """
        <ControlTemplate TargetType="Button" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <Border x:Name="B" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="46" Padding="{TemplateBinding Padding}">
            <ContentPresenter HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}" VerticalAlignment="{TemplateBinding VerticalContentAlignment}"/>
          </Border>
          <ControlTemplate.Triggers><Trigger Property="IsPressed" Value="True"><Setter TargetName="B" Property="Opacity" Value="0.6"/></Trigger></ControlTemplate.Triggers>
        </ControlTemplate>
        """);

    public static Button Btn(object content, Action click, Brush? back = null, double height = double.NaN)
    {
        var b = new Button { Template = Flat, VerticalContentAlignment = VerticalAlignment.Center, Content = content, Background = back ?? Brushes.Transparent, Focusable = false, BorderThickness = new Thickness(0), Height = height };
        b.Click += (_, _) => click();
        return b;
    }

    public static Grid Columns(double gap, params UIElement[] items)
    {
        var g = new Grid();
        for (int i = 0; i < items.Length; i++)
        {
            if (i > 0) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(gap) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(items[i], i * 2);
            g.Children.Add(items[i]);
        }
        return g;
    }

    public static StackPanel Stack(double gap, params FrameworkElement[] items)
    {
        var s = new StackPanel();
        for (int i = 0; i < items.Length; i++) { if (i > 0) items[i].Margin = new Thickness(0, gap, 0, 0); s.Children.Add(items[i]); }
        return s;
    }

    public static T Tall<T>(T e, double height) where T : FrameworkElement { e.Height = height; return e; }

    public static TextBlock Center(string text, double size, Brush? ink = null)
    {
        var t = Theme.Label(text, size, ink);
        t.TextAlignment = TextAlignment.Center;
        return t;
    }

    public static TextBlock Wrap(string text, double size, Brush? ink = null)
    {
        var t = Theme.Label(text, size, ink);
        t.TextWrapping = TextWrapping.Wrap;
        t.TextTrimming = TextTrimming.None;
        return t;
    }

    public static Border Card(UIElement body, double pad = 0) => new()
    {
        Background = Theme.Glass, CornerRadius = new CornerRadius(68), Padding = new Thickness(pad), Child = body
    };

    /// <summary>Karte im Seitenfluss, mit Überschrift und Abstand nach unten.</summary>
    public static Border Section(string title, FrameworkElement body, FrameworkElement? right = null)
    {
        var content = new StackPanel();
        if (title != "")
        {
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 34) };
            if (right != null) { DockPanel.SetDock(right, Dock.Right); right.VerticalAlignment = VerticalAlignment.Center; head.Children.Add(right); }
            head.Children.Add(Theme.Label(title, 46));
            content.Children.Add(head);
        }
        content.Children.Add(body);
        var card = Card(content, 48);
        card.Margin = new Thickness(0, 0, 0, 28);
        return card;
    }

    public static Viewbox Fit(FrameworkElement child, double width, double height) => new()
    {
        Width = width, Height = height, Child = child, StretchDirection = StretchDirection.DownOnly
    };

    public static ScrollViewer Scroll(UIElement content) => new()
    {
        Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        PanningMode = PanningMode.VerticalOnly, PanningDeceleration = 0.002, Focusable = false,
    };

    /// <summary>Seitentitel; Unterseiten bekommen links einen Zurück-Knopf.</summary>
    public static Border Header(TextBlock title, Action? back = null)
    {
        title.TextAlignment = TextAlignment.Center; title.VerticalAlignment = VerticalAlignment.Center;
        var g = new Grid { Height = 112, Children = { title } };
        if (back != null)
        {
            title.Margin = new Thickness(220, 0, 220, 0);
            var b = Btn(Theme.Label("‹ Zurück", 36), back, Theme.Track, 112);
            b.Width = 210; b.HorizontalAlignment = HorizontalAlignment.Left;
            g.Children.Add(b);
        }
        var card = Card(g, 30);
        card.Margin = new Thickness(0, 0, 0, 28);
        return card;
    }

    public static void Select(Button b, bool on)
    {
        b.Background = on ? Theme.AccentFill : Theme.Track;
        b.BorderBrush = Theme.Edge;
        b.BorderThickness = new Thickness(on ? 3 : 0);
    }

    /// <summary>Reihe von Knöpfen, von denen genau einer gewählt ist. Mark zeichnet die Auswahl neu.</summary>
    public static (FrameworkElement View, Action Mark) Choice<T>((string Name, T Value)[] options, Func<T> get, Action<T> set, double height = 150)
    {
        var buttons = new List<Button>();
        void Mark() { for (int i = 0; i < buttons.Count; i++) Select(buttons[i], EqualityComparer<T>.Default.Equals(options[i].Value, get())); }
        foreach (var o in options) buttons.Add(Btn(Theme.Label(o.Name, 40), () => { set(o.Value); Mark(); }, null, height));
        Mark();
        return (Columns(16, [.. buttons]), Mark);
    }

    /// <summary>Große Zahl mit Beschriftung darunter.</summary>
    public static FrameworkElement Fact(TextBlock value, string name, double width = 300) =>
        Stack(0, Fit(value, width, value.FontSize * 1.3), Center(name, 34, Theme.Dim));

    public static string F(float? v, string format, string unit) => v is { } x && float.IsFinite(x) ? x.ToString(format, De) + unit : "–";
    public static string Size(double gb) => gb >= 1000 ? (gb / 1024).ToString("0.0", De) + " TB" : gb.ToString("0", De) + " GB";
    public static string Rate(double? bytes) => bytes switch
    {
        null or double.NaN => "–",
        >= 1e9 => (bytes.Value / 1e9).ToString("0.0", De) + " GB/s",
        >= 1e6 => (bytes.Value / 1e6).ToString("0.0", De) + " MB/s",
        _ => (bytes.Value / 1e3).ToString("0", De) + " KB/s",
    };
    public static string Span(TimeSpan t) => t.TotalSeconds < 60 ? $"{Math.Max(0, (int)t.TotalSeconds)} s"
        : t.TotalMinutes < 60 ? $"{(int)t.TotalMinutes} min" : $"{(int)t.TotalHours} h {t.Minutes} min";
    public static string When(DateTime t) => t.Date == DateTime.Today ? t.ToString("HH:mm", De)
        : t.Date == DateTime.Today.AddDays(-1) ? "Gestern " + t.ToString("HH:mm", De) : t.ToString("d. MMM HH:mm", De);
}
