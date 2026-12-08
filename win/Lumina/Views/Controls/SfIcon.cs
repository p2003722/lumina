using System;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace Lumina.Views.Controls;

public enum SfIconKind
{
    SunMinFill,
    SunMaxFill,
    SpeakerMuteFill,
    SpeakerWave1Fill,
    SpeakerWave2Fill,
    SpeakerWave3Fill,
    GearFill,
    Link,
    Display,
    InputSwitch
}

public sealed class SfIcon : UserControl
{
    private readonly Viewbox _viewbox;
    private readonly Canvas _canvas;
    private SfIconKind _kind = SfIconKind.SunMaxFill;
    private Brush _iconForeground = new SolidColorBrush(Colors.White);

    public SfIconKind Kind
    {
        get => _kind;
        set
        {
            if (_kind != value)
            {
                _kind = value;
                RebuildShapes();
            }
        }
    }

    public double IconSize
    {
        get => _viewbox.Width;
        set
        {
            _viewbox.Width = value;
            _viewbox.Height = value;
        }
    }

    public Brush IconForeground
    {
        get => _iconForeground;
        set
        {
            _iconForeground = value;
            RebuildShapes();
        }
    }

    public SfIcon()
    {
        _canvas = new Canvas { Width = 24, Height = 24 };
        _viewbox = new Viewbox
        {
            Width = 16,
            Height = 16,
            Stretch = Stretch.Uniform,
            Child = _canvas
        };
        Content = _viewbox;
        IsHitTestVisible = false;
        RebuildShapes();
    }

    private void RebuildShapes()
    {
        _canvas.Children.Clear();
        switch (_kind)
        {
            case SfIconKind.SunMinFill:
                BuildSun(coreRadius: 3.4, rayInner: 5.5, rayOuter: 7.2, strokeW: 1.9);
                break;
            case SfIconKind.SunMaxFill:
                BuildSun(coreRadius: 4.5, rayInner: 7.0, rayOuter: 9.8, strokeW: 2.2);
                break;
            case SfIconKind.SpeakerMuteFill:
                BuildSpeaker(waves: 0, muted: true);
                break;
            case SfIconKind.SpeakerWave1Fill:
                BuildSpeaker(waves: 1, muted: false);
                break;
            case SfIconKind.SpeakerWave2Fill:
                BuildSpeaker(waves: 2, muted: false);
                break;
            case SfIconKind.SpeakerWave3Fill:
                BuildSpeaker(waves: 3, muted: false);
                break;
            case SfIconKind.GearFill:
                BuildGear();
                break;
            case SfIconKind.Link:
                BuildLink();
                break;
            case SfIconKind.Display:
                BuildDisplay();
                break;
            case SfIconKind.InputSwitch:
                BuildInputSwitch();
                break;
        }
    }

    private void BuildSun(double coreRadius, double rayInner, double rayOuter, double strokeW)
    {
        var core = new Ellipse
        {
            Width = coreRadius * 2,
            Height = coreRadius * 2,
            Fill = _iconForeground
        };
        Canvas.SetLeft(core, 12.0 - coreRadius);
        Canvas.SetTop(core, 12.0 - coreRadius);
        _canvas.Children.Add(core);

        for (int i = 0; i < 8; i++)
        {
            double a = i * Math.PI / 4.0;
            double c = Math.Cos(a);
            double s = Math.Sin(a);
            var line = new Line
            {
                X1 = 12.0 + c * rayInner,
                Y1 = 12.0 + s * rayInner,
                X2 = 12.0 + c * rayOuter,
                Y2 = 12.0 + s * rayOuter,
                Stroke = _iconForeground,
                StrokeThickness = strokeW,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            };
            _canvas.Children.Add(line);
        }
    }

    private void BuildSpeaker(int waves, bool muted)
    {
        double shiftX = (waves == 0 && !muted) ? 2.5 : 0.0;
        var cone = new Microsoft.UI.Xaml.Shapes.Path
        {
            Fill = _iconForeground,
            Data = ParseGeometry($"M {2.8 + shiftX:F1},9.2 L {6.0 + shiftX:F1},9.2 L {10.6 + shiftX:F1},5.2 C {11.3 + shiftX:F1},4.6 {12.2 + shiftX:F1},5.1 {12.2 + shiftX:F1},6.0 L {12.2 + shiftX:F1},18.0 C {12.2 + shiftX:F1},18.9 {11.3 + shiftX:F1},19.4 {10.6 + shiftX:F1},18.8 L {6.0 + shiftX:F1},14.8 L {2.8 + shiftX:F1},14.8 C {2.0 + shiftX:F1},14.8 {1.5 + shiftX:F1},14.2 {1.5 + shiftX:F1},13.4 L {1.5 + shiftX:F1},10.6 C {1.5 + shiftX:F1},9.8 {2.0 + shiftX:F1},9.2 {2.8 + shiftX:F1},9.2 Z")
        };
        _canvas.Children.Add(cone);

        if (muted)
        {
            AddRoundedLine(15.2, 9.2, 20.4, 14.8, 2.0);
            AddRoundedLine(20.4, 9.2, 15.2, 14.8, 2.0);
            return;
        }

        double[] radii = { 3.6, 6.4, 9.2 };
        for (int i = 0; i < Math.Min(3, waves); i++)
        {
            double r = radii[i];
            double dx = r * 0.72;
            double dy = r * 0.72;
            double cx = 12.2;
            double cy = 12.0;
            var arc = new Microsoft.UI.Xaml.Shapes.Path
            {
                Stroke = _iconForeground,
                StrokeThickness = 1.9,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Data = ParseGeometry($"M {cx + dx * 0.45:F2},{cy - dy:F2} A {r:F2},{r:F2} 0 0 1 {cx + dx * 0.45:F2},{cy + dy:F2}")
            };
            _canvas.Children.Add(arc);
        }
    }

    private void BuildGear()
    {
        var ring = new Ellipse
        {
            Width = 11.4,
            Height = 11.4,
            Stroke = _iconForeground,
            StrokeThickness = 2.6
        };
        Canvas.SetLeft(ring, 12.0 - 5.7);
        Canvas.SetTop(ring, 12.0 - 5.7);
        _canvas.Children.Add(ring);

        for (int i = 0; i < 8; i++)
        {
            double a = i * Math.PI / 4.0;
            double c = Math.Cos(a);
            double s = Math.Sin(a);
            AddRoundedLine(12.0 + c * 6.5, 12.0 + s * 6.5, 12.0 + c * 9.0, 12.0 + s * 9.0, 2.5);
        }
    }

    private void BuildLink()
    {
        var linkA = new Rectangle
        {
            Width = 10.5,
            Height = 6.2,
            RadiusX = 3.1,
            RadiusY = 3.1,
            Stroke = _iconForeground,
            StrokeThickness = 1.8
        };
        Canvas.SetLeft(linkA, 2.5);
        Canvas.SetTop(linkA, 8.9);
        _canvas.Children.Add(linkA);

        var linkB = new Rectangle
        {
            Width = 10.5,
            Height = 6.2,
            RadiusX = 3.1,
            RadiusY = 3.1,
            Stroke = _iconForeground,
            StrokeThickness = 1.8
        };
        Canvas.SetLeft(linkB, 11.0);
        Canvas.SetTop(linkB, 8.9);
        _canvas.Children.Add(linkB);
    }

    private void BuildDisplay()
    {
        var frame = new Rectangle
        {
            Width = 17.5,
            Height = 12.0,
            RadiusX = 2.3,
            RadiusY = 2.3,
            Stroke = _iconForeground,
            StrokeThickness = 1.9
        };
        Canvas.SetLeft(frame, 3.25);
        Canvas.SetTop(frame, 4.2);
        _canvas.Children.Add(frame);

        AddRoundedLine(12.0, 16.5, 12.0, 19.6, 1.9);
        AddRoundedLine(8.0, 20.0, 16.0, 20.0, 1.9);
    }

    private void BuildInputSwitch()
    {
        AddRoundedLine(4.5, 8.2, 18.5, 8.2, 1.8);
        AddRoundedLine(15.2, 5.2, 18.5, 8.2, 1.8);
        AddRoundedLine(15.2, 11.2, 18.5, 8.2, 1.8);

        AddRoundedLine(19.5, 15.8, 5.5, 15.8, 1.8);
        AddRoundedLine(8.8, 12.8, 5.5, 15.8, 1.8);
        AddRoundedLine(8.8, 18.8, 5.5, 15.8, 1.8);
    }

    private void AddRoundedLine(double x1, double y1, double x2, double y2, double thickness)
    {
        _canvas.Children.Add(new Line
        {
            X1 = x1,
            Y1 = y1,
            X2 = x2,
            Y2 = y2,
            Stroke = _iconForeground,
            StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        });
    }

    private static Geometry ParseGeometry(string pathData)
    {
        return (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), pathData);
    }
}
