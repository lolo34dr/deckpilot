using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using DeckPilot.Core;

namespace DeckPilot.Windows;
public static class VectorIcons
{
    // SVG-style path geometry, rendered natively by WPF at any scale.
    private static readonly string[] Paths = [
        "M3,5 L21,5 21,19 3,19 Z M6,9 L7,9 M10,9 L11,9 M14,9 L15,9 M18,9 L19,9 M6,12 L7,12 M10,12 L11,12 M14,12 L15,12 M18,12 L19,12 M7,16 L17,16",
        "M4,4 L20,4 20,20 4,20 Z M4,9 L20,9 M7,6.5 L8,6.5 M10,6.5 L11,6.5 M8,13 L16,13 M8,16 L13,16",
        "M3,7 L9,7 11,10 21,10 21,20 3,20 Z M3,7 L3,5 10,5 12,7 20,7 20,10",
        "M12,2 A10,10 0 1 1 11.99,2 M2,12 L22,12 M12,2 C5,8 5,16 12,22 M12,2 C19,8 19,16 12,22",
        "M5,5 L10,5 10,10 5,10 Z M14,14 L19,14 19,19 14,19 Z M10,7.5 L16.5,7.5 16.5,14 M13,11 L16.5,14 20,11",
        "M8,4 L20,12 8,20 Z",
        "M12,2 A10,10 0 1 1 11.99,2 M6,9 C10,7 15,7 18,10 M7,12 C10,10 14,10 17,13 M8,15 C11,14 13,14 16,16",
        "M9,5 A3,3 0 0 1 15,5 L15,12 A3,3 0 0 1 9,12 Z M6,11 L6,12 A6,6 0 0 0 18,12 L18,11 M12,18 L12,22 M8,22 L16,22",
        "M3,10 L7,10 12,5 12,19 7,14 3,14 Z M16,7 C21,10 21,14 16,17 M16,11 L18,13 21,10",
        "M3,4 L10,4 10,11 3,11 Z M14,4 L21,4 21,11 14,11 Z M3,15 L10,15 10,22 3,22 Z M14,18 L22,18 M19,15 L22,18 19,21",
        "M3,4 L21,4 21,17 3,17 Z M8,22 L16,22 M12,17 L12,22 M7,9 L10,12 16,7",
        "M3,12 L5,12 M7,8 L7,16 M10,5 L10,19 M13,9 L13,15 M16,3 L16,21 M19,7 L19,17 M22,12 L23,12"
    ];
    private static readonly ImageSource[] Images = Create();
    private static readonly Lazy<ImageSource> DeezerImage = new(LoadDeezerSvg);
    private static ImageSource[] Create()
    {
        var images = new List<ImageSource>();
        foreach (string path in Paths)
        {
            var geometry = Geometry.Parse(path);
            var drawing = new GeometryDrawing(null, new Pen(new SolidColorBrush(Color.FromRgb(205, 207, 213)), 1.35) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, geometry);
            var group = new DrawingGroup();
            group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 24, 24))));
            group.Children.Add(drawing);
            var image = new DrawingImage(group); image.Freeze(); images.Add(image);
        }
        return images.ToArray();
    }
    public static ImageSource ForKind(ActionKind kind) => kind == ActionKind.Deezer
        ? DeezerImage.Value
        : (uint)kind < Images.Length ? Images[(int)kind] : Images[0];

    private static ImageSource LoadDeezerSvg()
    {
        using var stream = typeof(VectorIcons).Assembly.GetManifestResourceStream("DeckPilot.Assets.deezer.svg")
            ?? throw new InvalidOperationException("Le logo SVG de Deezer est introuvable.");
        var root = XDocument.Load(stream).Root ?? throw new InvalidOperationException("Le logo SVG de Deezer est invalide.");
        var viewBox = ((string?)root.Attribute("viewBox") ?? "").Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (viewBox.Length != 4 || !SvgNumber(viewBox[0], out double left) || !SvgNumber(viewBox[1], out double top)
            || !SvgNumber(viewBox[2], out double width) || !SvgNumber(viewBox[3], out double height) || width <= 0 || height <= 0)
            throw new InvalidOperationException("Le logo SVG de Deezer a une zone d’affichage invalide.");

        var drawing = new DrawingGroup();
        drawing.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(left, top, width, height))));
        foreach (var rectangle in root.Elements().Where(element => element.Name.LocalName == "rect"))
        {
            if (!SvgNumber((string?)rectangle.Attribute("x"), out double x)
                || !SvgNumber((string?)rectangle.Attribute("y"), out double y)
                || !SvgNumber((string?)rectangle.Attribute("width"), out double rectangleWidth)
                || !SvgNumber((string?)rectangle.Attribute("height"), out double rectangleHeight)
                || rectangleWidth <= 0 || rectangleHeight <= 0)
                throw new InvalidOperationException("Le logo SVG de Deezer contient un rectangle invalide.");

            string fill = (string?)rectangle.Attribute("fill") ?? throw new InvalidOperationException("Le logo SVG de Deezer ne précise pas sa couleur.");
            var brush = new SolidColorBrush(SvgColor(fill));
            brush.Freeze();
            drawing.Children.Add(new GeometryDrawing(brush, null, new RectangleGeometry(new Rect(x, y, rectangleWidth, rectangleHeight))));
        }
        if (drawing.Children.Count == 1) throw new InvalidOperationException("Le logo SVG de Deezer ne contient aucun élément graphique.");
        var image = new DrawingImage(drawing);
        image.Freeze();
        return image;
    }

    private static bool SvgNumber(string? text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private static Color SvgColor(string value)
    {
        if (value.Length != 7 || value[0] != '#'
            || !byte.TryParse(value.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte red)
            || !byte.TryParse(value.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte green)
            || !byte.TryParse(value.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte blue))
            throw new InvalidOperationException("Le logo SVG de Deezer contient une couleur non prise en charge.");
        return Color.FromRgb(red, green, blue);
    }
}
public static class ApplicationIcons
{
    private static readonly Dictionary<string, ImageSource> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lazy<ImageSource> DeckPilotIcon = new(() =>
    {
        var logo = new BitmapImage(new Uri("pack://application:,,,/Assets/DeckPilot.png"));
        logo.Freeze();
        return logo;
    });
    public static ImageSource ForTarget(string target)
    {
        if (ApplicationTarget.IsDeckPilot(target)) return DeckPilotIcon.Value;
        if (string.IsNullOrWhiteSpace(target) || ApplicationTarget.IsPackaged(target) || !File.Exists(target)) return VectorIcons.ForKind(ActionKind.Application);
        if (Cache.TryGetValue(target, out var cached)) return cached;
        var info = new ShellFileInfo();
        if (SHGetFileInfo(target, 0, ref info, (uint)Marshal.SizeOf<ShellFileInfo>(), 0x100 | 0x4000) != IntPtr.Zero && info.Icon != IntPtr.Zero)
        {
            IntPtr largeIcon = IntPtr.Zero; IImageList? list = null;
            try
            {
                var iid = typeof(IImageList).GUID;
                if (SHGetImageList(2, ref iid, out list) >= 0) list.GetIcon(info.IconIndex, 1, out largeIcon);
                var bitmap = Imaging.CreateBitmapSourceFromHIcon(largeIcon != IntPtr.Zero ? largeIcon : info.Icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                bitmap.Freeze(); Cache[target] = bitmap; return bitmap;
            }
            finally { if (largeIcon != IntPtr.Zero) DestroyIcon(largeIcon); if (list != null) Marshal.ReleaseComObject(list); DestroyIcon(info.Icon); }
        }
        return VectorIcons.ForKind(ActionKind.Application);
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct ShellFileInfo
    {
        public IntPtr Icon; public int IconIndex; public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SHGetFileInfo(string path, uint attributes, ref ShellFileInfo info, uint size, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("shell32.dll")] private static extern int SHGetImageList(int size, ref Guid iid, out IImageList list);
    [ComImport, Guid("46EB5926-582E-4017-9FDF-E8998DAA0950"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IImageList
    {
        [PreserveSig] int Add(IntPtr image, IntPtr mask, out int index);
        [PreserveSig] int ReplaceIcon(int index, IntPtr icon, out int result);
        [PreserveSig] int SetOverlayImage(int image, int overlay);
        [PreserveSig] int Replace(int index, IntPtr image, IntPtr mask);
        [PreserveSig] int AddMasked(IntPtr image, uint color, out int index);
        [PreserveSig] int Draw(IntPtr parameters);
        [PreserveSig] int Remove(int index);
        [PreserveSig] int GetIcon(int index, uint flags, out IntPtr icon);
    }
}
public sealed class ApplicationIconConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => ApplicationIcons.ForTarget(value as string ?? "");
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
public static class Motion
{
    private sealed class State
    {
        public TransformGroup? Group;
        public ScaleTransform? Scale;
        public TranslateTransform? Translation;
        public bool AnimatesOpacity;
    }

    private static readonly ConditionalWeakTable<UIElement, State> States = new();
    private static bool buttonTransitionsRegistered;
    public static bool ReduceMotion { get; set; }

    public static void InitializeButtonTransitions()
    {
        if (buttonTransitionsRegistered) return;
        buttonTransitionsRegistered = true;
        EventManager.RegisterClassHandler(typeof(Button), UIElement.MouseEnterEvent, new MouseEventHandler(ButtonMouseEnter), true);
        EventManager.RegisterClassHandler(typeof(Button), UIElement.MouseLeaveEvent, new MouseEventHandler(ButtonMouseLeave), true);
    }

    private static void ButtonMouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is Button { IsEnabled: true } button && button is not DeckKeyButton)
            AnimateScale(button, 1.016);
    }

    private static void ButtonMouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is Button button && button is not DeckKeyButton)
            AnimateScale(button, 1);
    }

    public static void Reveal(UIElement element)
    {
        var state = States.GetValue(element, _ => new State());
        var translation = state.Translation ??= AddTransform(element, state, new TranslateTransform());
        if (ReduceMotion || !SystemParameters.ClientAreaAnimation)
        {
            Reset(element, state);
            return;
        }

        var opacity = (double)element.GetAnimationBaseValue(UIElement.OpacityProperty);
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(opacity * .84, opacity,
            TimeSpan.FromMilliseconds(165))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        });
        state.AnimatesOpacity = true;
        translation.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(5, 0,
            TimeSpan.FromMilliseconds(165))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        });
    }

    public static void AnimateScale(UIElement element, double target)
    {
        if (ReduceMotion || !SystemParameters.ClientAreaAnimation)
        {
            if (States.TryGetValue(element, out var existing)) ResetScale(existing);
            return;
        }

        var state = States.GetValue(element, _ => new State());
        var scale = state.Scale ??= AddTransform(element, state, new ScaleTransform());
        if (element.RenderTransform == state.Group) element.RenderTransformOrigin = new Point(.5, .5);
        double fromX = scale.ScaleX, fromY = scale.ScaleY;
        var easing = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(fromX, target,
            TimeSpan.FromMilliseconds(125)) { FillBehavior = FillBehavior.Stop, EasingFunction = easing });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(fromY, target,
            TimeSpan.FromMilliseconds(125)) { FillBehavior = FillBehavior.Stop, EasingFunction = easing });
    }

    public static void ResetTree(DependencyObject root)
    {
        if (root is UIElement element && States.TryGetValue(element, out var state)) Reset(element, state);
        if (root is not Visual && root is not System.Windows.Media.Media3D.Visual3D) return;
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++) ResetTree(VisualTreeHelper.GetChild(root, i));
    }

    private static void Reset(UIElement element, State state)
    {
        if (state.AnimatesOpacity) element.BeginAnimation(UIElement.OpacityProperty, null);
        state.AnimatesOpacity = false;
        state.Translation?.BeginAnimation(TranslateTransform.YProperty, null);
        ResetScale(state);
    }

    private static void ResetScale(State state)
    {
        state.Scale?.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        state.Scale?.BeginAnimation(ScaleTransform.ScaleYProperty, null);
    }

    private static T AddTransform<T>(UIElement element, State state, T transform) where T : Transform
    {
        if (state.Group == null)
        {
            var group = new TransformGroup();
            if (element.RenderTransform != Transform.Identity) group.Children.Add(element.RenderTransform);
            element.RenderTransform = state.Group = group;
        }
        state.Group.Children.Add(transform);
        return transform;
    }
}

public static class DarkChrome
{
    public static void Attach(Window window)
    {
        window.SourceInitialized += (_, _) =>
        {
            int enabled = 1;
            var handle = new WindowInteropHelper(window).Handle;
            if (DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int)) != 0)
                DwmSetWindowAttribute(handle, 19, ref enabled, sizeof(int));
        };
    }
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}

public static class BrandAssets
{
    public static System.Drawing.Icon CreateTrayIcon()
    {
        using var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/DeckPilot.png"))!.Stream;
        using var original = new System.Drawing.Bitmap(stream);
        using var small = new System.Drawing.Bitmap(original, new System.Drawing.Size(32, 32));
        IntPtr handle = small.GetHicon();
        try { using var borrowed = System.Drawing.Icon.FromHandle(handle); return (System.Drawing.Icon)borrowed.Clone(); }
        finally { DestroyIcon(handle); }
    }
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
}
