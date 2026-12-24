using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Windowly.Core.Icons;

namespace Windowly.Studio;

/// <summary>Apps shown as an icon with a name, and the menus that open from them.</summary>
internal static class AppTiles
{
    public static Button Create(FrameworkElement owner, string name, Image image, Action<Button> click)
    {
        (image.Width, image.Height) = (56, 56);
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        var content = new StackPanel();
        content.Children.Add(image);
        content.Children.Add(new TextBlock { Text = name, FontSize = 12, Margin = new(0, 8, 0, 0), TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        var tile = new Button { Style = (Style)owner.FindResource("IconItem"), Content = content, Tag = name, ToolTip = name };
        AutomationProperties.SetName(tile, name);
        tile.Click += (_, _) => click(tile);
        return tile;
    }

    public static void OpenMenu(FrameworkElement owner, Button tile, params ReadOnlySpan<(string Text, bool Chosen, Action Click)> items)
    {
        var menu = new ContextMenu { PlacementTarget = tile, Style = (Style)owner.FindResource("Menu") };
        foreach (var (text, chosen, click) in items)
        {
            var item = new MenuItem { Header = text, IsChecked = chosen, Style = (Style)owner.FindResource("MenuChoice") };
            item.Click += (_, _) => click();
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    /// <summary>The three ways an app's icon can be. Choosing gives a picture, "" for the original, or null for an automatic one.</summary>
    public static (string, bool, Action)[] IconChoices(FrameworkElement owner, string app, IconSettings icons, Action<string?> choose)
    {
        var choice = icons.For(app);
        return
        [
            ("Windowly icon", choice is null, () => choose(null)),
            ("Original icon", choice is { Picture: "" }, () => choose("")),
            ("Your own picture…", choice is { Picture.Length: > 0 }, () =>
            {
                var dialog = new OpenFileDialog
                {
                    Title = $"Choose a picture for {app}", Filter = "Pictures and icons|*.png;*.ico;*.jpg;*.jpeg;*.webp;*.bmp;*.gif;*.heic;*.exe",
                    InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                };
                if (dialog.ShowDialog(Window.GetWindow(owner)) == true) choose(dialog.FileName);
            }),
        ];
    }

    public static BitmapSource ToImage(IconPixels icon)
    {
        const int size = 128;
        var scale = (double)size / Math.Max(icon.Width, icon.Height);
        var small = icon.Resized(Math.Max(1, (int)(icon.Width * scale)), Math.Max(1, (int)(icon.Height * scale)));
        var image = BitmapSource.Create(small.Width, small.Height, 96, 96, PixelFormats.Bgra32, null, small.ToBgra(), small.Width * 4);
        image.Freeze();
        return image;
    }
}
