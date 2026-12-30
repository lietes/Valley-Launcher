using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ValleyLauncher.App.Behaviors;
using ValleyLauncher.App.Nexus;
using ValleyLauncher.Core.Nexus;

namespace ValleyLauncher.App.Views;

/// <summary>
/// Renders the parsed BBCode of a Nexus description with WPF inlines only.
/// No HTML is ever executed and images are loaded by the WPF image stack, not a browser.
/// </summary>
public partial class BbCodeView : UserControl
{
    public static readonly DependencyProperty BlocksProperty = DependencyProperty.Register(
        nameof(Blocks),
        typeof(IReadOnlyList<BbcBlock>),
        typeof(BbCodeView),
        new PropertyMetadata(null, OnBlocksChanged));

    public static readonly DependencyProperty ImageCacheProperty = DependencyProperty.Register(
        nameof(ImageCache),
        typeof(IImageCache),
        typeof(BbCodeView),
        new PropertyMetadata(null, OnImageCacheChanged));

    public static readonly DependencyProperty ImageMaxWidthProperty = DependencyProperty.Register(
        nameof(ImageMaxWidth),
        typeof(double),
        typeof(BbCodeView),
        new PropertyMetadata(640.0));

    private static void OnImageCacheChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is BbCodeView view && e.OldValue is null && e.NewValue is not null && view.Blocks is not null)
        {
            view.Rebuild();
        }
    }

    private CancellationTokenSource? _imageCts;

    public BbCodeView()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => ScheduleMore();
        Unloaded += (_, _) => CancelImages();
    }

    public IReadOnlyList<BbcBlock>? Blocks
    {
        get => (IReadOnlyList<BbcBlock>?)GetValue(BlocksProperty);
        set => SetValue(BlocksProperty, value);
    }

    public IImageCache? ImageCache
    {
        get => (IImageCache?)GetValue(ImageCacheProperty);
        set => SetValue(ImageCacheProperty, value);
    }

    public double ImageMaxWidth
    {
        get => (double)GetValue(ImageMaxWidthProperty);
        set => SetValue(ImageMaxWidthProperty, value);
    }

    public void ScrollToTop() => DescriptionScroll.ScrollToTop();

    private void CancelImages()
    {
        _imageCts?.Cancel();
        _imageCts?.Dispose();
        _imageCts = null;
    }

    private static void OnBlocksChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is BbCodeView view)
        {
            view.Rebuild();
        }
    }

    private int _nextBlock;
    private DispatcherOperation? _more;

    private void Rebuild()
    {
        _more?.Abort();
        _more = null;
        CancelImages();
        _imageCts = new CancellationTokenSource();
        _nextBlock = 0;
        Host.Children.Clear();
        DescriptionScroll.ScrollToTop();
        AppendBatch();
    }

    // 长说明按时间和段落数共同切片，留出输入和绘制的机会。
    // 切走时暂停，返回时继续；换模组时丢弃尚未执行的旧批次。
    private void AppendBatch()
    {
        _more = null;
        if (Blocks is not { } blocks) return;
        var start = Stopwatch.GetTimestamp();
        var limit = Math.Min(blocks.Count, _nextBlock + 16);
        while (_nextBlock < limit)
        {
            var element = BuildBlock(blocks[_nextBlock++], 0);
            if (element is not null) Host.Children.Add(element);
            if (_nextBlock >= 8 && Stopwatch.GetElapsedTime(start).TotalMilliseconds >= 4) break;
        }
        ScheduleMore();
    }

    private void ScheduleMore()
    {
        if (_more != null || Blocks is not { } blocks || _nextBlock >= blocks.Count || !IsVisible) return;
        _more = Dispatcher.InvokeAsync(() =>
        {
            _more = null;
            if (IsVisible) AppendBatch();
        }, DispatcherPriority.Background);
    }

    private FrameworkElement? BuildBlock(BbcBlock block, int depth)
    {
        if (depth > 8)
        {
            return null;
        }

        switch (block)
        {
            case BbcParagraph paragraph:
                return BuildParagraph(paragraph.Inlines);
            case BbcListBlock list:
                return BuildList(list, depth);
            case BbcQuoteBlock quote:
                return Wrap(quote.Blocks, depth, "LineBrush", new Thickness(3, 0, 0, 0));
            case BbcSpoilerBlock spoiler:
                return BuildSpoiler(spoiler, depth);
            case BbcCodeBlock code:
                return BuildCode(code.Text);
            case BbcImageBlock image:
                return BuildImage(image.Url, image.Alt);
            default:
                return null;
        }
    }

    private TextBlock BuildParagraph(IReadOnlyList<BbcInline> inlines)
    {
        var text = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10),
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        text.SetResourceReference(TextBlock.FontSizeProperty, "BodyFontSize");

        AppendInlines(text.Inlines, inlines);
        return text;
    }

    private void AppendInlines(InlineCollection target, IReadOnlyList<BbcInline> inlines, bool insideLink = false)
    {
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case BbcText text:
                    target.Add(new Run(text.Text));
                    break;
                case BbcLineBreak:
                    target.Add(new LineBreak());
                    break;
                case BbcBold bold:
                    AppendInlines(WrapRun(target, new Span { FontWeight = FontWeights.Medium }), bold.Children, insideLink);
                    break;
                case BbcItalic italic:
                    AppendInlines(WrapRun(target, new Italic()), italic.Children, insideLink);
                    break;
                case BbcUnderline underline:
                    AppendInlines(WrapRun(target, new Underline()), underline.Children, insideLink);
                    break;
                case BbcStrike strike:
                    var span = new Span { TextDecorations = TextDecorations.Strikethrough };
                    target.Add(span);
                    AppendInlines(span.Inlines, strike.Children, insideLink);
                    break;
                case BbcLink link:
                    if (insideLink)
                    {
                        if (link.Children.Count > 0)
                        {
                            AppendInlines(target, link.Children, insideLink: true);
                        }
                        else if (!string.IsNullOrWhiteSpace(link.Url))
                        {
                            target.Add(new Run(link.Url));
                        }
                    }
                    else
                    {
                        target.Add(BuildLink(link));
                    }

                    break;
                case BbcInlineImage image:
                    var container = new InlineUIContainer();
                    var element = BuildImage(image.Url, image.Alt);
                    if (element is not null)
                    {
                        container.Child = element;
                        target.Add(container);
                    }

                    break;
            }
        }
    }

    private static InlineCollection WrapRun(InlineCollection target, Span span)
    {
        target.Add(span);
        return span.Inlines;
    }

    private Hyperlink BuildLink(BbcLink link)
    {
        var hyperlink = new Hyperlink
        {
            TextDecorations = null,
        };
        hyperlink.SetResourceReference(TextElement.ForegroundProperty, "AccentBrush");

        if (BbCodeParser.IsSafeUrl(link.Url, out var uri))
        {
            hyperlink.NavigateUri = uri;
            hyperlink.RequestNavigate += (_, e) =>
            {
                e.Handled = true;
                OpenExternal(e.Uri.AbsoluteUri);
            };
        }

        AppendInlines(hyperlink.Inlines, link.Children, insideLink: true);
        if (hyperlink.Inlines.Count == 0)
        {
            hyperlink.Inlines.Add(new Run(link.Url));
        }

        return hyperlink;
    }

    private FrameworkElement BuildList(BbcListBlock block, int depth)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        var index = 1;
        foreach (var item in block.Items)
        {
            var row = new Grid { Margin = new Thickness(depth == 0 ? 8 : 18, 2, 0, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var marker = new TextBlock
            {
                Text = block.Ordered ? $"{index}." : "•",
                Margin = new Thickness(0, 0, 8, 0),
            };
            marker.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            marker.SetResourceReference(TextBlock.FontSizeProperty, "BodyFontSize");
            Grid.SetColumn(marker, 0);
            row.Children.Add(marker);

            var content = new StackPanel();
            foreach (var child in item)
            {
                var element = BuildBlock(child, depth + 1);
                if (element is not null)
                {
                    content.Children.Add(element);
                }
            }

            Grid.SetColumn(content, 1);
            row.Children.Add(content);
            panel.Children.Add(row);
            index++;
        }

        return panel;
    }

    private FrameworkElement Wrap(IReadOnlyList<BbcBlock> blocks, int depth, string brushKey, Thickness border)
    {
        var inner = new StackPanel();
        foreach (var child in blocks)
        {
            var element = BuildBlock(child, depth + 1);
            if (element is not null)
            {
                inner.Children.Add(element);
            }
        }

        var frame = new Border
        {
            BorderThickness = border,
            Padding = new Thickness(10, 4, 0, 4),
            Margin = new Thickness(0, 0, 0, 10),
            Child = inner,
        };
        frame.SetResourceReference(Border.BorderBrushProperty, brushKey);
        return frame;
    }

    private FrameworkElement BuildSpoiler(BbcSpoilerBlock spoiler, int depth)
    {
        var expander = new Expander
        {
            Header = string.IsNullOrWhiteSpace(spoiler.Title) ? "剧透内容（点击展开）" : spoiler.Title,
            Margin = new Thickness(0, 0, 0, 10)
        };
        expander.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
        expander.Expanded += (_, _) =>
        {
            expander.Content ??= Wrap(spoiler.Blocks, depth, "LineBrush", new Thickness(3, 0, 0, 0));
        };
        return expander;
    }

    private FrameworkElement BuildCode(string text)
    {
        var code = new TextBlock
        {
            Text = text, TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Consolas"),
            FontSize = Math.Max(11, Metric("BodyFontSize", 14) - 2)
        };
        code.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        var frame = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 0, 0, 10),
            Child = code
        };
        frame.SetResourceReference(Border.BackgroundProperty, "SurfaceAltBrush");
        frame.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        return frame;
    }

    private FrameworkElement? BuildImage(string url, string? alt)
    {
        if (!BbCodeParser.IsSafeUrl(url, out var uri) || uri is null)
        {
            return null;
        }

        var maxWidth = Math.Clamp(ImageMaxWidth, 320, 1024);
        var maxHeight = maxWidth > 680 ? 480 : 360;
        var decodeWidth = (int)Math.Round(maxWidth);

        // 加载成功前先折叠不占位，彻底避免慢图或死链先撑出 200~360px 空白再突然塌缩。
        var image = new Image
        {
            MaxWidth = maxWidth,
            MaxHeight = maxHeight,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 4, 0, 10),
            ToolTip = string.IsNullOrWhiteSpace(alt) ? url : alt,
            Visibility = Visibility.Collapsed,
            Opacity = 0,
        };

        if (ImageCache is { } cache)
        {
            var token = _imageCts?.Token ?? CancellationToken.None;
            _ = LoadCachedImageAsync(image, cache, uri.AbsoluteUri, decodeWidth, token);
            return image;
        }

        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = uri;
            bitmap.DecodePixelWidth = decodeWidth;
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.DelayCreation;
            bitmap.EndInit();
            bitmap.DownloadCompleted += (_, _) =>
            {
                if (bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0)
                {
                    image.Visibility = Visibility.Visible;
                    Motion.FadeIn(image, 0, 180);
                }
            };
            bitmap.DownloadFailed += (_, _) => image.Visibility = Visibility.Collapsed;
            image.Source = bitmap;
            if (!bitmap.IsDownloading && bitmap.PixelWidth > 0)
            {
                image.Visibility = Visibility.Visible;
                image.Opacity = 1;
            }
        }
        catch
        {
            return null;
        }

        image.ImageFailed += (_, _) => image.Visibility = Visibility.Collapsed;
        return image;
    }

    private static async Task LoadCachedImageAsync(Image image, IImageCache cache, string url, int decodeWidth, CancellationToken token)
    {
        try
        {
            var bytes = await cache.GetAsync(url, token);
            var source = await ImageHelper.DecodeAsync(bytes, decodeWidth, token);
            if (token.IsCancellationRequested || source is null) return;
            image.Source = source;
            image.Visibility = Visibility.Visible;
            Motion.FadeIn(image, 0, 190);
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            // 加载失败保持折叠，不占空白。
        }
    }

    private static void OpenExternal(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            // Ignore: browser may be unavailable.
        }
    }

    private double Metric(string key, double fallback)
    {
        return TryFindResource(key) is double value ? value : fallback;
    }
}
