using System;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace Lumina.Views.Controls;

public sealed class LuminaSlider : UserControl
{
    private const double TrackMarginX = 9.0;
    private const double TrackHeight = 6.0;
    private const double ThumbHostSize = 18.0;

    private readonly Grid _root;
    private readonly Border _trackBg;
    private readonly Border _activeFill;
    private readonly Grid _thumbHost;
    private readonly Ellipse _thumbHalo;
    private readonly Ellipse _thumbKnob;

    private double _minimum;
    private double _maximum = 100.0;
    private double _stepFrequency = 1.0;
    private double _value = 50.0;
    private bool _isDragging;
    private bool _isHovered;

    public event EventHandler<double>? ValueChanged;

    public double Minimum
    {
        get => _minimum;
        set
        {
            _minimum = value;
            UpdateVisuals();
        }
    }

    public double Maximum
    {
        get => _maximum;
        set
        {
            _maximum = value;
            UpdateVisuals();
        }
    }

    public double StepFrequency
    {
        get => _stepFrequency;
        set => _stepFrequency = value > 0 ? value : 1.0;
    }

    /// <summary>
    /// Programmatic setter updates visuals silently without firing ValueChanged.
    /// </summary>
    public double Value
    {
        get => _value;
        set
        {
            _value = ClampToRange(value);
            UpdateVisuals();
        }
    }

    public LuminaSlider()
    {
        Height = 26;
        MinWidth = 60;
        IsTabStop = false;

        _root = new Grid
        {
            Height = 26,
            Background = new SolidColorBrush(Colors.Transparent),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center
        };

        _trackBg = new Border
        {
            Height = TrackHeight,
            CornerRadius = new CornerRadius(TrackHeight / 2.0),
            Background = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)),
            Margin = new Thickness(TrackMarginX, 0, TrackMarginX, 0),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        var fillGradient = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0)
        };
        fillGradient.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 224, 109, 20), Offset = 0.0 });
        fillGradient.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 246, 193, 54), Offset = 1.0 });

        _activeFill = new Border
        {
            Height = TrackHeight,
            CornerRadius = new CornerRadius(TrackHeight / 2.0),
            Background = fillGradient,
            Margin = new Thickness(TrackMarginX, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
            Width = 0
        };

        _thumbHalo = new Ellipse
        {
            Width = ThumbHostSize,
            Height = ThumbHostSize,
            Fill = new SolidColorBrush(Color.FromArgb(55, 0, 0, 0)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        _thumbKnob = new Ellipse
        {
            Width = 14,
            Height = 14,
            Fill = new SolidColorBrush(Colors.White),
            Stroke = new SolidColorBrush(Color.FromArgb(48, 0, 0, 0)),
            StrokeThickness = 0.75,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        _thumbHost = new Grid
        {
            Width = ThumbHostSize,
            Height = ThumbHostSize,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        _thumbHost.Children.Add(_thumbHalo);
        _thumbHost.Children.Add(_thumbKnob);

        _root.Children.Add(_trackBg);
        _root.Children.Add(_activeFill);
        _root.Children.Add(_thumbHost);
        Content = _root;

        _root.SizeChanged += (_, _) => UpdateVisuals();
        _root.PointerEntered += OnPointerEntered;
        _root.PointerExited += OnPointerExited;
        _root.PointerPressed += OnPointerPressed;
        _root.PointerMoved += OnPointerMoved;
        _root.PointerReleased += OnPointerReleased;
        _root.PointerCaptureLost += OnPointerCaptureLost;
        _root.PointerWheelChanged += OnPointerWheelChanged;
    }

    private void OnPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _isHovered = true;
        UpdateThumbState();
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        _isHovered = false;
        UpdateThumbState();
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.GetCurrentPoint(_root).Properties.IsLeftButtonPressed)
        {
            _isDragging = true;
            _root.CapturePointer(e.Pointer);
            UpdateThumbState();
            UpdateFromPointerX(e.GetCurrentPoint(_root).Position.X);
            e.Handled = true;
        }
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDragging) return;
        UpdateFromPointerX(e.GetCurrentPoint(_root).Position.X);
        e.Handled = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDragging) return;
        _isDragging = false;
        _root.ReleasePointerCaptures();
        UpdateThumbState();
        e.Handled = true;
    }

    private void OnPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        _isDragging = false;
        UpdateThumbState();
    }

    private void OnPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        int delta = e.GetCurrentPoint(_root).Properties.MouseWheelDelta;
        if (delta == 0) return;

        double next = delta > 0 ? _value + _stepFrequency : _value - _stepFrequency;
        CommitUserValue(next);
        e.Handled = true;
    }

    private void UpdateFromPointerX(double x)
    {
        double trackWidth = Math.Max(1.0, _root.ActualWidth - (TrackMarginX * 2.0));
        double frac = Math.Clamp((x - TrackMarginX) / trackWidth, 0.0, 1.0);
        double min = Math.Min(_minimum, _maximum);
        double max = Math.Max(_minimum, _maximum);
        double raw = min + frac * (max - min);
        CommitUserValue(raw);
    }

    private void CommitUserValue(double raw)
    {
        double stepped = SnapToStep(raw);
        if (Math.Abs(stepped - _value) < 1e-6) return;

        _value = stepped;
        UpdateVisuals();
        ValueChanged?.Invoke(this, _value);
    }

    private double SnapToStep(double raw)
    {
        double min = Math.Min(_minimum, _maximum);
        double max = Math.Max(_minimum, _maximum);
        double step = _stepFrequency > 0 ? _stepFrequency : 1.0;
        double snapped = min + Math.Round((raw - min) / step) * step;
        return Math.Clamp(Math.Round(snapped, 4), min, max);
    }

    private double ClampToRange(double raw)
    {
        double min = Math.Min(_minimum, _maximum);
        double max = Math.Max(_minimum, _maximum);
        return Math.Clamp(raw, min, max);
    }

    private void UpdateThumbState()
    {
        bool active = _isDragging || _isHovered;
        _thumbKnob.Width = active ? 16 : 14;
        _thumbKnob.Height = active ? 16 : 14;
        _thumbHalo.Fill = new SolidColorBrush(_isDragging
            ? Color.FromArgb(90, 245, 184, 46)
            : active
                ? Color.FromArgb(65, 245, 184, 46)
                : Color.FromArgb(55, 0, 0, 0));
    }

    private void UpdateVisuals()
    {
        double min = Math.Min(_minimum, _maximum);
        double max = Math.Max(_minimum, _maximum);
        double span = Math.Max(1e-6, max - min);
        double clamped = Math.Clamp(_value, min, max);
        double frac = Math.Clamp((clamped - min) / span, 0.0, 1.0);

        double totalW = _root.ActualWidth;
        if (totalW <= TrackMarginX * 2.0) return;

        double trackWidth = totalW - (TrackMarginX * 2.0);
        double fillW = trackWidth * frac;

        _activeFill.Width = Math.Max(0.0, fillW);
        double thumbLeft = TrackMarginX + fillW - (ThumbHostSize / 2.0);
        _thumbHost.Margin = new Thickness(thumbLeft, 0, 0, 0);
    }
}
