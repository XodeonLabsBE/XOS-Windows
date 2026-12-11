using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace XOS.App.Windows;

public partial class XosInternalWindow : UserControl
{
    private Size _restoreSize;
    private Point _restorePosition;

    public XosInternalWindow(string key, string title, UIElement content, double width, double height)
    {
        InitializeComponent();
        Key = key;
        Title = title;
        Width = width;
        Height = height;
        _restoreSize = new Size(width, height);
        TitleText.Text = title;
        Body.Content = content;
    }

    public string Key { get; }
    public string Title { get; }
    public bool IsMinimized { get; private set; }
    public bool IsMaximized { get; private set; }
    public event EventHandler? Activated;
    public event EventHandler? Minimized;
    public event EventHandler? Closed;
    public Func<Rect>? MaximizeBoundsProvider { get; set; }

    public void Restore()
    {
        if (IsMinimized)
        {
            IsMinimized = false;
            Visibility = Visibility.Visible;
        }
        if (IsMaximized)
        {
            IsMaximized = false;
            Width = _restoreSize.Width;
            Height = _restoreSize.Height;
            Canvas.SetLeft(this, _restorePosition.X);
            Canvas.SetTop(this, _restorePosition.Y);
            MaximizeButton.Content = "□";
        }
        Activated?.Invoke(this, EventArgs.Empty);
    }

    public void Maximize(Rect bounds)
    {
        if (!IsMaximized)
        {
            _restoreSize = new Size(Width, Height);
            _restorePosition = new Point(Canvas.GetLeft(this), Canvas.GetTop(this));
            IsMaximized = true;
            Canvas.SetLeft(this, bounds.X);
            Canvas.SetTop(this, bounds.Y);
            Width = bounds.Width;
            Height = bounds.Height;
            MaximizeButton.Content = "❐";
        }
        else Restore();
        Activated?.Invoke(this, EventArgs.Empty);
    }

    public void UpdateMaximizeBounds(Rect bounds)
    {
        if (!IsMaximized) return;
        Canvas.SetLeft(this, bounds.X);
        Canvas.SetTop(this, bounds.Y);
        Width = Math.Max(MinWidth, bounds.Width);
        Height = Math.Max(MinHeight, bounds.Height);
    }

    public void MinimizeFromOwner()
    {
        IsMinimized = true;
        Visibility = Visibility.Collapsed;
        Minimized?.Invoke(this, EventArgs.Empty);
    }

    private void DragThumb_DragStarted(object sender, DragStartedEventArgs e) => Activated?.Invoke(this, EventArgs.Empty);
    private void ResizeThumb_DragStarted(object sender, DragStartedEventArgs e) => Activated?.Invoke(this, EventArgs.Empty);

    private void DragThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (IsMaximized) Restore();
        Canvas.SetLeft(this, Math.Max(0, Canvas.GetLeft(this) + e.HorizontalChange));
        Canvas.SetTop(this, Math.Max(0, Canvas.GetTop(this) + e.VerticalChange));
    }

    private void ResizeThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (IsMaximized) return;
        Width = Math.Max(MinWidth, Width + e.HorizontalChange);
        Height = Math.Max(MinHeight, Height + e.VerticalChange);
        Activated?.Invoke(this, EventArgs.Empty);
    }

    private void Minimize_Click(object sender, RoutedEventArgs e)
    {
        MinimizeFromOwner();
    }

    private void Maximize_Click(object sender, RoutedEventArgs e) => Maximize(MaximizeBoundsProvider?.Invoke() ?? new Rect(0, 0, Math.Max(300, ActualWidth), Math.Max(200, ActualHeight)));
    private void Close_Click(object sender, RoutedEventArgs e) => Closed?.Invoke(this, EventArgs.Empty);
}
