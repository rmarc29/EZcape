using System;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace EZcape
{
    /// <summary>
    /// Small animation helpers for the story screens: panel transitions, staggered entrances,
    /// typewriter and "decoding" text. Everything is skipped when Windows animations are turned off.
    /// </summary>
    public static class Motion
    {
        /// <summary>False when the user turned off animations in Windows (accessibility setting).</summary>
        public static bool Enabled => SystemParameters.ClientAreaAnimation;

        private static readonly IEasingFunction EaseOut = new CubicEase { EasingMode = EasingMode.EaseOut };
        private static readonly IEasingFunction EaseIn = new CubicEase { EasingMode = EasingMode.EaseIn };

        // ------------------------------------------------------------------
        // Panels
        // ------------------------------------------------------------------

        /// <summary>Fades the element in while it slides from an offset to its place.</summary>
        public static void SlideIn(UIElement element, double fromX, double fromY, int durationMs = 360, int delayMs = 0)
        {
            element.Visibility = Visibility.Visible;
            var transform = GetTranslate(element);
            element.BeginAnimation(UIElement.OpacityProperty, null);
            transform.BeginAnimation(TranslateTransform.XProperty, null);
            transform.BeginAnimation(TranslateTransform.YProperty, null);
            element.Opacity = 1; transform.X = 0; transform.Y = 0;
            if (!Enabled) return;

            // Key frames hold the start state during the delay, so staggered items wait out of sight.
            var begin = TimeSpan.FromMilliseconds(delayMs);
            var duration = TimeSpan.FromMilliseconds(durationMs);
            element.BeginAnimation(UIElement.OpacityProperty, BuildDelayedFade(begin, duration));
            transform.BeginAnimation(TranslateTransform.XProperty, BuildDelayedMove(fromX, begin, duration));
            transform.BeginAnimation(TranslateTransform.YProperty, BuildDelayedMove(fromY, begin, duration));
        }

        private static DoubleAnimationUsingKeyFrames BuildDelayedMove(double from, TimeSpan begin, TimeSpan duration)
        {
            var move = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
            move.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            move.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(begin)));
            move.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(begin + duration), EaseOut));
            return move;
        }

        private static DoubleAnimationUsingKeyFrames BuildDelayedFade(TimeSpan begin, TimeSpan duration)
        {
            var fade = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
            fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(begin)));
            fade.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(begin + duration), EaseOut));
            return fade;
        }

        /// <summary>Fades the element out while it slides away, then collapses it.</summary>
        public static void SlideOut(UIElement element, double toX, double toY, int durationMs = 220, Action? completed = null)
        {
            var transform = GetTranslate(element);
            if (!Enabled)
            {
                element.Visibility = Visibility.Collapsed;
                completed?.Invoke();
                return;
            }

            var duration = TimeSpan.FromMilliseconds(durationMs);
            var fade = new DoubleAnimation(element.Opacity, 0, duration) { EasingFunction = EaseIn };
            fade.Completed += (_, _) =>
            {
                element.Visibility = Visibility.Collapsed;
                element.BeginAnimation(UIElement.OpacityProperty, null);
                transform.BeginAnimation(TranslateTransform.XProperty, null);
                transform.BeginAnimation(TranslateTransform.YProperty, null);
                element.Opacity = 1; transform.X = 0; transform.Y = 0;
                completed?.Invoke();
            };
            transform.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, toX, duration) { EasingFunction = EaseIn });
            transform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, toY, duration) { EasingFunction = EaseIn });
            element.BeginAnimation(UIElement.OpacityProperty, fade);
        }

        /// <summary>A short "bump" (e.g. when a step is ticked).</summary>
        public static void Pulse(UIElement element, double scale = 1.45, int durationMs = 320)
        {
            if (!Enabled) return;
            var transform = GetScale(element);
            var animation = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(durationMs) };
            animation.KeyFrames.Add(new EasingDoubleKeyFrame(scale, KeyTime.FromPercent(0.35), EaseOut));
            animation.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(1), new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.6 }));
            transform.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
            transform.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
        }

        /// <summary>A rubber stamp hitting the page: drops from large to its size.</summary>
        public static void Stamp(UIElement element, int delayMs = 0)
        {
            element.Visibility = Visibility.Visible;
            if (!Enabled) return;
            var transform = GetScale(element);
            var begin = TimeSpan.FromMilliseconds(delayMs);
            var duration = TimeSpan.FromMilliseconds(420);
            var drop = new DoubleAnimation(2.2, 1, duration) { BeginTime = begin, EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 } };
            transform.BeginAnimation(ScaleTransform.ScaleXProperty, drop);
            transform.BeginAnimation(ScaleTransform.ScaleYProperty, drop);
            element.BeginAnimation(UIElement.OpacityProperty, BuildDelayedFade(begin, TimeSpan.FromMilliseconds(200)));
        }

        /// <summary>A very slow zoom on a picture, like a camera drifting over a photo.</summary>
        public static void Drift(UIElement element)
        {
            var transform = GetScale(element);
            if (!Enabled)
            {
                transform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                transform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                return;
            }
            var zoom = new DoubleAnimation(1, 1.08, TimeSpan.FromSeconds(18))
            {
                AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            transform.BeginAnimation(ScaleTransform.ScaleXProperty, zoom);
            transform.BeginAnimation(ScaleTransform.ScaleYProperty, zoom);
        }

        public static void StopDrift(UIElement element)
        {
            var transform = GetScale(element);
            transform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            transform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        }

        private static TranslateTransform GetTranslate(UIElement element)
        {
            if (element.RenderTransform is TranslateTransform translate && !translate.IsFrozen) return translate;
            if (element.RenderTransform is TransformGroup group)
            {
                foreach (var child in group.Children) if (child is TranslateTransform t && !t.IsFrozen) return t;
            }
            translate = new TranslateTransform();
            element.RenderTransform = translate;
            return translate;
        }

        private static ScaleTransform GetScale(UIElement element)
        {
            if (element.RenderTransform is ScaleTransform scale && !scale.IsFrozen) return scale;
            scale = new ScaleTransform();
            element.RenderTransformOrigin = new Point(0.5, 0.5);
            element.RenderTransform = scale;
            return scale;
        }

        // ------------------------------------------------------------------
        // Text effects (attached properties)
        // ------------------------------------------------------------------

        /// <summary>
        /// Types the text out, one character at a time, with a block caret.
        /// A click on the text shows it all at once.
        /// </summary>
        public static readonly DependencyProperty TypewriterTextProperty = DependencyProperty.RegisterAttached(
            "TypewriterText", typeof(string), typeof(Motion), new PropertyMetadata(null, OnTypewriterTextChanged));

        public static string? GetTypewriterText(DependencyObject element) => (string?)element.GetValue(TypewriterTextProperty);
        public static void SetTypewriterText(DependencyObject element, string? value) => element.SetValue(TypewriterTextProperty, value);

        private static readonly DependencyProperty TypewriterTimerProperty = DependencyProperty.RegisterAttached(
            "TypewriterTimer", typeof(DispatcherTimer), typeof(Motion));

        private static void OnTypewriterTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not TextBlock textBlock) return;
            (textBlock.GetValue(TypewriterTimerProperty) as DispatcherTimer)?.Stop();

            string full = e.NewValue as string ?? "";
            if (!Enabled || full.Length == 0)
            {
                textBlock.Text = full;
                return;
            }

            int shown = 0;
            var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(14) };
            textBlock.SetValue(TypewriterTimerProperty, timer);

            void Finish()
            {
                timer.Stop();
                textBlock.Text = full;
                textBlock.MouseLeftButtonDown -= SkipHandler;
            }
            void SkipHandler(object sender, MouseButtonEventArgs args) => Finish();

            textBlock.MouseLeftButtonDown += SkipHandler;
            textBlock.Text = "▌";
            timer.Tick += (_, _) =>
            {
                // Faster on long texts, so a briefing never takes more than a few seconds.
                shown = Math.Min(full.Length, shown + Math.Max(1, full.Length / 220));
                if (shown >= full.Length) { Finish(); return; }
                textBlock.Text = full.Substring(0, shown) + "▌";
            };
            timer.Start();
        }

        /// <summary>
        /// Shows the text as if it were being decrypted: random glyphs settle into the real letters, left to right.
        /// </summary>
        public static readonly DependencyProperty DecodeTextProperty = DependencyProperty.RegisterAttached(
            "DecodeText", typeof(string), typeof(Motion), new PropertyMetadata(null, OnDecodeTextChanged));

        public static string? GetDecodeText(DependencyObject element) => (string?)element.GetValue(DecodeTextProperty);
        public static void SetDecodeText(DependencyObject element, string? value) => element.SetValue(DecodeTextProperty, value);

        private static readonly DependencyProperty DecodeTimerProperty = DependencyProperty.RegisterAttached(
            "DecodeTimer", typeof(DispatcherTimer), typeof(Motion));

        private const string DecodeGlyphs = "▓▒░█#/\\<>_=+01XZ";
        private static readonly Random Random = new Random();

        private static void OnDecodeTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not TextBlock textBlock) return;
            (textBlock.GetValue(DecodeTimerProperty) as DispatcherTimer)?.Stop();

            string full = e.NewValue as string ?? "";
            if (!Enabled || full.Length == 0)
            {
                textBlock.Text = full;
                return;
            }

            const int steps = 18;
            int step = 0;
            var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(28) };
            textBlock.SetValue(DecodeTimerProperty, timer);
            timer.Tick += (_, _) =>
            {
                step++;
                if (step >= steps) { timer.Stop(); textBlock.Text = full; return; }
                int settled = full.Length * step / steps;
                var builder = new StringBuilder(full.Length);
                for (int i = 0; i < full.Length; i++)
                {
                    char c = full[i];
                    builder.Append(i < settled || char.IsWhiteSpace(c) ? c : DecodeGlyphs[Random.Next(DecodeGlyphs.Length)]);
                }
                textBlock.Text = builder.ToString();
            };
            textBlock.Text = new string('░', full.Length);
            timer.Start();
        }
    }
}
