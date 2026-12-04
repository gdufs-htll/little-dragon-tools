using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

internal enum DragonMood { Idle, Working, Waiting, Done }

internal sealed class DragonExpression : FrameworkElement
{
    private const int CompressMilliseconds = 93;
    private const int BlendStartMilliseconds = 97;
    private const int BlendFrameMilliseconds = 21;
    private const int HoldMilliseconds = BlendStartMilliseconds + DragonPoseFrames.Count * BlendFrameMilliseconds;
    private const int ReboundMilliseconds = 226;
    private const int TransitionMilliseconds = 334;

    private static readonly Geometry LeftLid = Shape("M185,253 C201,236 227,235 246,245 C252,251 254,260 248,267 C231,274 208,280 198,272 C190,267 188,260 185,253 Z");
    private static readonly Geometry RightLid = Shape("M292,232 C309,215 340,208 357,217 C355,233 343,246 330,250 C312,254 300,253 295,247 Z");
    private static readonly Geometry ClosedLeft = Shape("M191,256 Q217,247 246,255");
    private static readonly Geometry ClosedRight = Shape("M298,236 Q323,222 352,226");
    private static readonly Brush LeftSkin = ColorBrush(255, 235, 232);
    private static readonly Brush RightSkin = ColorBrush(255, 235, 236);
    private static readonly Pen LidInk = EyePen();

    private static readonly DependencyProperty EyesClosedProperty = DependencyProperty.Register(
        "EyesClosed", typeof(double), typeof(DragonExpression),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty PoseProgressProperty = DependencyProperty.Register(
        "PoseProgress", typeof(double), typeof(DragonExpression),
        new PropertyMetadata(0.0, OnPoseProgressChanged));

    private readonly ImageDrawing display;
    private readonly ScaleTransform transition;
    private readonly IReadOnlyDictionary<DragonMood, BitmapSource> poses;
    private readonly Random random = new Random();
    private DragonMood mood;
    private DateTimeOffset nextBlink = DateTimeOffset.UtcNow.AddSeconds(6);
    private BitmapSource nextPortrait;
    private DragonPoseFrames poseFrames;
    private BitmapSource[] inBetween;
    private double startWidth;
    private double startHeight;

    internal DragonExpression(Image portrait, ScaleTransform transition,
        IReadOnlyDictionary<DragonMood, BitmapSource> poses)
    {
        this.transition = transition;
        this.poses = poses;
        BitmapSource idle = poses[DragonMood.Idle];
        // All frames share this drawing and its bounds. Changing pixels doesn't replace the Image source.
        display = new ImageDrawing(idle, new Rect(0, 0, idle.PixelWidth, idle.PixelHeight));
        portrait.Source = new DrawingImage(display);
        Width = 560;
        Height = 478;
        IsHitTestVisible = false;
        if (SystemParameters.ClientAreaAnimation)
            poseFrames = new DragonPoseFrames(poses.Values);
    }

    internal void Update(DragonMood nextMood, DateTimeOffset now)
    {
        if (mood != nextMood)
        {
            mood = nextMood;
            BeginAnimation(EyesClosedProperty, null);
            nextBlink = NextBlink(now);
            ChangePose(poses[mood], SystemParameters.ClientAreaAnimation);
        }
        if (mood == DragonMood.Idle && now >= nextBlink)
        {
            nextBlink = NextBlink(now);
            if (SystemParameters.ClientAreaAnimation)
                BeginAnimation(EyesClosedProperty, Motion(0, 0, 1, 90, 1, 150, 0, 245));
        }
    }

    internal void Reset()
    {
        mood = DragonMood.Idle;
        nextBlink = NextBlink(DateTimeOffset.UtcNow);
        BeginAnimation(EyesClosedProperty, null);
        ChangePose(poses[DragonMood.Idle], false);
    }

    private DateTimeOffset NextBlink(DateTimeOffset now)
    {
        return now.AddSeconds(random.Next(6, 13));
    }

    private void ChangePose(BitmapSource next, bool animate)
    {
        var previous = (BitmapSource)display.ImageSource;
        nextPortrait = null;
        inBetween = null;
        BeginAnimation(PoseProgressProperty, null);
        if (!animate || object.ReferenceEquals(previous, next))
        {
            display.ImageSource = next;
            transition.ScaleX = 1;
            transition.ScaleY = 1;
            return;
        }

        startWidth = transition.ScaleX;
        startHeight = transition.ScaleY;
        if (poseFrames == null)
            poseFrames = new DragonPoseFrames(poses.Values);
        inBetween = poseFrames.Get(previous, next);
        nextPortrait = next;
        BeginAnimation(PoseProgressProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(TransitionMilliseconds)));
    }

    private static void OnPoseProgressChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        ((DragonExpression)sender).DrawPoseFrame((double)args.NewValue * TransitionMilliseconds);
    }

    private void DrawPoseFrame(double elapsed)
    {
        if (nextPortrait == null)
            return;

        transition.ScaleX = PoseScale(elapsed, startWidth, 0.953, 1.018);
        transition.ScaleY = PoseScale(elapsed, startHeight, 0.880, 1.009);
        if (elapsed >= BlendStartMilliseconds)
        {
            int index = (int)((elapsed - BlendStartMilliseconds) / BlendFrameMilliseconds);
            BitmapSource frame = index < inBetween.Length ? inBetween[index] : nextPortrait;
            if (!object.ReferenceEquals(display.ImageSource, frame))
                display.ImageSource = frame;
        }
        if (elapsed >= TransitionMilliseconds)
        {
            nextPortrait = null;
            inBetween = null;
        }
    }

    private static double PoseScale(double elapsed, double start, double compressed, double rebound)
    {
        if (elapsed < CompressMilliseconds)
            return Blend(start, compressed, elapsed / CompressMilliseconds);
        if (elapsed <= HoldMilliseconds)
            return compressed;
        if (elapsed < ReboundMilliseconds)
            return Blend(compressed, rebound, (elapsed - HoldMilliseconds) / (ReboundMilliseconds - HoldMilliseconds));
        return Blend(rebound, 1, (elapsed - ReboundMilliseconds) / (TransitionMilliseconds - ReboundMilliseconds));
    }

    private static double Blend(double from, double to, double progress)
    {
        double eased = progress < 0.5 ? 2 * progress * progress
            : 1 - 2 * (1 - progress) * (1 - progress);
        return from + (to - from) * eased;
    }

    protected override void OnRender(DrawingContext context)
    {
        double eyesClosed = (double)GetValue(EyesClosedProperty);
        if (eyesClosed <= 0.02)
            return;

        context.PushOpacity(eyesClosed);
        context.DrawGeometry(LeftSkin, null, LeftLid);
        context.DrawGeometry(RightSkin, null, RightLid);
        context.DrawGeometry(null, LidInk, ClosedLeft);
        context.DrawGeometry(null, LidInk, ClosedRight);
        context.Pop();
    }

    private static DoubleAnimationUsingKeyFrames Motion(params double[] beats)
    {
        var motion = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseInOut };
        for (int index = 0; index < beats.Length; index += 2)
            motion.KeyFrames.Add(new EasingDoubleKeyFrame(beats[index],
                KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(beats[index + 1])), ease));
        return motion;
    }

    private static Geometry Shape(string data)
    {
        Geometry geometry = Geometry.Parse(data);
        geometry.Freeze();
        return geometry;
    }

    private static Brush ColorBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static Pen EyePen()
    {
        var pen = new Pen(ColorBrush(103, 67, 101), 3.8)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        pen.Freeze();
        return pen;
    }
}

internal sealed class DragonPoseFrames
{
    internal const int Count = 3;
    private readonly int width;
    private readonly int height;
    private readonly int stride;
    private readonly Dictionary<Tuple<BitmapSource, BitmapSource>, BitmapSource[]> frames =
        new Dictionary<Tuple<BitmapSource, BitmapSource>, BitmapSource[]>();

    internal DragonPoseFrames(IEnumerable<BitmapSource> originals)
    {
        var poses = new List<BitmapSource>(originals);
        var halfSize = new TransformedBitmap(poses[0], new ScaleTransform(0.5, 0.5));
        width = halfSize.PixelWidth;
        height = halfSize.PixelHeight;
        stride = width * 4;

        var pixels = new byte[poses.Count][];
        for (int index = 0; index < poses.Count; index++)
            pixels[index] = ReadPixels(poses[index]);
        for (int from = 0; from < poses.Count; from++)
        {
            for (int to = from + 1; to < poses.Count; to++)
            {
                var forward = Mix(pixels[from], pixels[to]);
                frames.Add(Tuple.Create(poses[from], poses[to]), forward);
                frames.Add(Tuple.Create(poses[to], poses[from]), new[] { forward[2], forward[1], forward[0] });
            }
        }
    }

    internal BitmapSource[] Get(BitmapSource previous, BitmapSource next)
    {
        BitmapSource[] between;
        if (frames.TryGetValue(Tuple.Create(previous, next), out between))
            return between;

        // A rapid change can start from an intermediate frame rather than one of the four originals.
        return Mix(ReadPixels(previous), ReadPixels(next));
    }

    private byte[] ReadPixels(BitmapSource source)
    {
        if (source.PixelWidth != width || source.PixelHeight != height)
            source = new TransformedBitmap(source, new ScaleTransform(
                (double)width / source.PixelWidth, (double)height / source.PixelHeight));
        if (source.Format != PixelFormats.Pbgra32)
            source = new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
        var pixels = new byte[stride * height];
        source.CopyPixels(pixels, stride, 0);
        return pixels;
    }

    private BitmapSource[] Mix(byte[] first, byte[] last)
    {
        var between = new BitmapSource[Count];
        for (int step = 0; step < between.Length; step++)
        {
            int lastWeight = step + 1;
            int firstWeight = 4 - lastWeight;
            byte[] mixed = new byte[first.Length];
            // Mixing premultiplied pixels keeps overlapping opaque areas fully opaque while the art changes.
            for (int offset = 0; offset < mixed.Length; offset++)
                mixed[offset] = (byte)((first[offset] * firstWeight + last[offset] * lastWeight + 2) / 4);
            var frame = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, mixed, stride);
            frame.Freeze();
            between[step] = frame;
        }
        return between;
    }
}
