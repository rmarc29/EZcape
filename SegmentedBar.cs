using System;
using System.Windows;
using System.Windows.Media;

namespace EZcape
{
    /// <summary>
    /// A progress bar drawn as a row of separate cells, filled from the left.
    /// A cell that is only partly reached is drawn partly filled.
    /// </summary>
    public class SegmentedBar : FrameworkElement
    {
        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
            nameof(Value), typeof(double), typeof(SegmentedBar),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty SegmentsProperty = DependencyProperty.Register(
            nameof(Segments), typeof(int), typeof(SegmentedBar),
            new FrameworkPropertyMetadata(20, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty GapProperty = DependencyProperty.Register(
            nameof(Gap), typeof(double), typeof(SegmentedBar),
            new FrameworkPropertyMetadata(2.0, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty FillBrushProperty = DependencyProperty.Register(
            nameof(FillBrush), typeof(Brush), typeof(SegmentedBar),
            new FrameworkPropertyMetadata(Brushes.Orange, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty TrackBrushProperty = DependencyProperty.Register(
            nameof(TrackBrush), typeof(Brush), typeof(SegmentedBar),
            new FrameworkPropertyMetadata(Brushes.DimGray, FrameworkPropertyMetadataOptions.AffectsRender));

        /// <summary>Progress from 0 to 100.</summary>
        public double Value
        {
            get => (double)GetValue(ValueProperty);
            set => SetValue(ValueProperty, value);
        }

        public int Segments
        {
            get => (int)GetValue(SegmentsProperty);
            set => SetValue(SegmentsProperty, value);
        }

        public double Gap
        {
            get => (double)GetValue(GapProperty);
            set => SetValue(GapProperty, value);
        }

        public Brush FillBrush
        {
            get => (Brush)GetValue(FillBrushProperty);
            set => SetValue(FillBrushProperty, value);
        }

        public Brush TrackBrush
        {
            get => (Brush)GetValue(TrackBrushProperty);
            set => SetValue(TrackBrushProperty, value);
        }

        public SegmentedBar()
        {
            SnapsToDevicePixels = true;
        }

        protected override Size MeasureOverride(Size availableSize) =>
            new Size(0, double.IsInfinity(availableSize.Height) ? 8 : Math.Min(availableSize.Height, 8));

        protected override void OnRender(DrawingContext dc)
        {
            int segments = Math.Max(1, Segments);
            double width = ActualWidth;
            double height = ActualHeight;
            double gap = Math.Max(0, Gap);
            double cellWidth = (width - gap * (segments - 1)) / segments;
            if (cellWidth <= 0 || height <= 0) return;

            double filled = Math.Clamp(Value, 0, 100) / 100.0 * segments;

            for (int i = 0; i < segments; i++)
            {
                double x = i * (cellWidth + gap);
                var cell = new Rect(x, 0, cellWidth, height);
                dc.DrawRectangle(TrackBrush, null, cell);

                double part = Math.Clamp(filled - i, 0, 1);
                if (part > 0)
                {
                    dc.DrawRectangle(FillBrush, null, new Rect(x, 0, cellWidth * part, height));
                }
            }
        }
    }
}
