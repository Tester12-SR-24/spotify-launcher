using Avalonia;
using Avalonia.Controls;
using Path = Avalonia.Controls.Shapes.Path;      // not System.IO.Path
using Avalonia.Media;

namespace SpotifyLauncher.Views;

/// <summary>
/// A 24 x 24 icon grid scaled to fit. A plain Path with Stretch="Uniform" anchors a non-square icon to its
/// top-left corner, so tall or wide icons look off-centre; drawing on the whole grid keeps every icon centred.
/// </summary>
public class IconView : Viewbox
{
    public static readonly StyledProperty<Geometry> DataProperty = AvaloniaProperty.Register<IconView, Geometry>(nameof(Data));
    public static readonly StyledProperty<IBrush> FillProperty = AvaloniaProperty.Register<IconView, IBrush>(nameof(Fill));

    readonly Path _path = new Path { Stretch = Stretch.None };

    static IconView()
    {
        DataProperty.Changed.AddClassHandler<IconView>((v, e) => v._path.Data = e.NewValue as Geometry);
        FillProperty.Changed.AddClassHandler<IconView>((v, e) =>
        {
            if (e.NewValue is IBrush b) v._path.Fill = b;       // when unset, the style rules for Path still apply
        });
    }

    public IconView()
    {
        Stretch = Stretch.Uniform;
        IsHitTestVisible = false;
        var grid = new Canvas { Width = 24, Height = 24 };
        grid.Children.Add(_path);
        Child = grid;
    }

    public Geometry Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }
    public IBrush Fill { get => GetValue(FillProperty); set => SetValue(FillProperty, value); }
}
