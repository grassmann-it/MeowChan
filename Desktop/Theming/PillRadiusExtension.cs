using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Markup.Xaml;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Markup.Xaml.MarkupExtensions.CompiledBindings;

namespace MeowChan.Desktop.Theming;

/// <summary>Fits the themed pill corners to the arranged control and its border.</summary>
public sealed class PillRadiusExtension(string resourceKey) : MarkupExtension
{
    // ChipOutline uses its own renderer and accounts for its stroke there.
    public bool Borderless { get; set; }

    public override MultiBinding ProvideValue(IServiceProvider serviceProvider) => CreateBinding(resourceKey, Borderless);

    internal static MultiBinding ForControl() => CreateBinding(DesignTokenKeys.ShapeRadiusPill, borderless: false);

    private static MultiBinding CreateBinding(string key, bool borderless)
    {
        MultiBinding binding = new()
        {
            Bindings = { new DynamicResourceExtension(key), Self(Visual.BoundsProperty) },
            Converter = RadiusConverter.Instance
        };
        if (!borderless) binding.Bindings.Add(Self(Border.BorderThicknessProperty));
        return binding;
    }

    private static CompiledBinding Self(AvaloniaProperty property) =>
        new(new CompiledBindingPathBuilder().Self().Property(property, PropertyInfoAccessorFactory.CreateAvaloniaPropertyAccessor).Build());

    private sealed class RadiusConverter : IMultiValueConverter
    {
        internal static readonly RadiusConverter Instance = new();

        public object Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
        {
            if (values[0] is not CornerRadius limit || values[1] is not Rect bounds)
                return AvaloniaProperty.UnsetValue;

            Thickness border = values.Count == 3 && values[2] is Thickness thickness ? thickness : default;
            bool bothEnds = limit.TopLeft > 0 && limit.TopRight > 0;
            // Avalonia takes its radius at the centre of the border stroke. The outer edge then has radius height / 2.
            double radius = Math.Max(0, Math.Min((bounds.Height - (border.Top + border.Bottom) / 2) / 2,
                (bounds.Width - (border.Left + border.Right) / 2) / (bothEnds ? 2 : 1)));
            return new CornerRadius(Math.Min(limit.TopLeft, radius), Math.Min(limit.TopRight, radius),
                Math.Min(limit.BottomRight, radius), Math.Min(limit.BottomLeft, radius));
        }
    }
}
