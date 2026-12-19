using System.Collections;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using QRCoder;

namespace DroidDeviceStudio.App.Controls;

/// <summary>
/// Draws <see cref="Text"/> as a QR code: black modules on white with the quiet zone, in both themes (phone cameras
/// read dark-on-light best). Square, as large as the control allows; modules snap to whole pixels.
/// </summary>
public sealed class QrCodeView : Control
{
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<QrCodeView, string?>(nameof(Text));

    private List<BitArray>? _modules;

    static QrCodeView() => AffectsRender<QrCodeView>(TextProperty);

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty)
        {
            _modules = null;
            if (!string.IsNullOrEmpty(Text))
            {
                using var generator = new QRCodeGenerator();
                using var data = generator.CreateQrCode(Text, QRCodeGenerator.ECCLevel.M);
                _modules = [.. data.ModuleMatrix.Select(row => new BitArray(row))];
            }
        }
    }

    public override void Render(DrawingContext context)
    {
        var size = Math.Min(Bounds.Width, Bounds.Height);
        context.FillRectangle(Brushes.White, new Rect(0, 0, size, size));
        if (_modules is not { Count: > 0 } modules)
        {
            return;
        }

        var count = modules.Count;
        var module = Math.Max(1, Math.Floor(size / count));
        var offset = Math.Floor((size - (module * count)) / 2);
        for (var y = 0; y < count; y++)
        {
            for (var x = 0; x < count; x++)
            {
                if (modules[y][x])
                {
                    context.FillRectangle(Brushes.Black, new Rect(offset + (x * module), offset + (y * module), module, module));
                }
            }
        }
    }
}
