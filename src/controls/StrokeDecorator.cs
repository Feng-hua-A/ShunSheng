using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace LiveCaptionsTranslator
{
    /// <summary>
    /// 影院级字幕描边排版器：
    /// 1. 完整监听 TextBlock 与所有 Run 的 Text / Foreground / FontSize / LineHeight 变更（修复旧版上一句不刷新的缺陷）；
    /// 2. 支持精准行间距（LineSpacing 倍数）与字间距（LetterSpacing 像素），自动换行、居中/左对齐、多 Run 独立着色；
    /// 3. 描边与填充一体化绘制，零错位、零裁切。
    /// </summary>
    public class StrokeDecorator : Decorator
    {
        public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
            nameof(Stroke),
            typeof(Brush),
            typeof(StrokeDecorator),
            new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty StrokeThicknessProperty = DependencyProperty.Register(
            nameof(StrokeThickness),
            typeof(double),
            typeof(StrokeDecorator),
            new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty LineSpacingProperty = DependencyProperty.Register(
            nameof(LineSpacing),
            typeof(double),
            typeof(StrokeDecorator),
            new FrameworkPropertyMetadata(1.35, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty LetterSpacingProperty = DependencyProperty.Register(
            nameof(LetterSpacing),
            typeof(double),
            typeof(StrokeDecorator),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

        public Brush Stroke
        {
            get => (Brush)GetValue(StrokeProperty);
            set => SetValue(StrokeProperty, value);
        }

        public double StrokeThickness
        {
            get => (double)GetValue(StrokeThicknessProperty);
            set => SetValue(StrokeThicknessProperty, value);
        }

        public double LineSpacing
        {
            get => (double)GetValue(LineSpacingProperty);
            set => SetValue(LineSpacingProperty, value);
        }

        public double LetterSpacing
        {
            get => (double)GetValue(LetterSpacingProperty);
            set => SetValue(LetterSpacingProperty, value);
        }

        private readonly record struct StyledGlyph(
            string Text,
            FormattedText Formatted,
            double AdvanceWidth,
            bool IsLineBreak);

        protected override void OnVisualChildrenChanged(DependencyObject visualAdded, DependencyObject visualRemoved)
        {
            base.OnVisualChildrenChanged(visualAdded, visualRemoved);

            if (visualRemoved is TextBlock oldTextBlock)
            {
                UnregisterTextBlockListeners(oldTextBlock);
                UnregisterRunListeners(oldTextBlock);
            }

            if (visualAdded is TextBlock newTextBlock)
            {
                RegisterTextBlockListeners(newTextBlock);
                RegisterRunListeners(newTextBlock);
            }
        }

        private double ResolveLineHeight(TextBlock tb)
        {
            double factor = Math.Clamp(LineSpacing, 1.0, 2.4);
            return Math.Max(tb.FontSize * 1.05, tb.FontSize * factor);
        }

        private List<List<StyledGlyph>> BuildWrappedLines(TextBlock tb, double maxWidth, double dpi)
        {
            var lines = new List<List<StyledGlyph>>();
            var curLine = new List<StyledGlyph>();
            double curWidth = 0;
            double letterSpace = Math.Clamp(LetterSpacing, 0.0, 12.0);
            bool wrap = tb.TextWrapping != TextWrapping.NoWrap;

            IEnumerable<(string Text, FontFamily Family, double Size, FontWeight Weight, FontStyle Style, FontStretch Stretch, Brush Foreground)> segments;
            if (tb.Inlines != null && tb.Inlines.Count > 0)
            {
                segments = tb.Inlines.OfType<Run>().Select(run => (
                    run.Text ?? string.Empty,
                    run.FontFamily ?? tb.FontFamily,
                    GetValue(run, Run.FontSizeProperty, tb.FontSize),
                    GetValue(run, Run.FontWeightProperty, tb.FontWeight),
                    GetValue(run, Run.FontStyleProperty, tb.FontStyle),
                    GetValue(run, Run.FontStretchProperty, tb.FontStretch),
                    run.Foreground ?? tb.Foreground));
            }
            else
            {
                segments = new[]
                {
                    (tb.Text ?? string.Empty, tb.FontFamily, tb.FontSize, tb.FontWeight, tb.FontStyle, tb.FontStretch, tb.Foreground)
                };
            }

            foreach (var seg in segments)
            {
                if (string.IsNullOrEmpty(seg.Text)) continue;
                var typeface = new Typeface(seg.Family, seg.Style, seg.Weight, seg.Stretch);
                var enumerator = StringInfo.GetTextElementEnumerator(seg.Text);

                while (enumerator.MoveNext())
                {
                    string elem = enumerator.GetTextElement();
                    if (elem == "\r") continue;
                    if (elem == "\n")
                    {
                        lines.Add(curLine);
                        curLine = new List<StyledGlyph>();
                        curWidth = 0;
                        continue;
                    }

                    var ft = new FormattedText(
                        elem,
                        CultureInfo.CurrentUICulture,
                        tb.FlowDirection,
                        typeface,
                        seg.Size,
                        seg.Foreground,
                        dpi);

                    double glyphW = ft.WidthIncludingTrailingWhitespace;
                    double extra = curLine.Count > 0 ? letterSpace : 0;

                    if (wrap && curLine.Count > 0 && curWidth + extra + glyphW > maxWidth)
                    {
                        lines.Add(curLine);
                        curLine = new List<StyledGlyph>();
                        curWidth = 0;
                        extra = 0;
                    }

                    curLine.Add(new StyledGlyph(elem, ft, glyphW, false));
                    curWidth += extra + glyphW;
                }
            }

            if (curLine.Count > 0 || lines.Count == 0)
                lines.Add(curLine);

            // 去掉末尾空换行导致的底部多余空白行
            while (lines.Count > 1 && lines[^1].Count == 0)
                lines.RemoveAt(lines.Count - 1);

            return lines;
        }

        protected override Size MeasureOverride(Size constraint)
        {
            if (Child is not TextBlock tb)
                return base.MeasureOverride(constraint);

            double lineHeight = ResolveLineHeight(tb);
            if (Math.Abs(tb.LineHeight - lineHeight) > 0.1)
                tb.LineHeight = lineHeight;

            if (LetterSpacing <= 0.05)
            {
                tb.Measure(constraint);
                return tb.DesiredSize;
            }

            double availW = double.IsInfinity(constraint.Width) || constraint.Width <= 1
                ? 2000.0
                : Math.Max(1.0, constraint.Width);
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var lines = BuildWrappedLines(tb, availW, dpi);
            double letterSpace = Math.Clamp(LetterSpacing, 0.0, 12.0);

            double maxLineW = 0;
            foreach (var line in lines)
            {
                double w = 0;
                for (int i = 0; i < line.Count; i++)
                    w += line[i].AdvanceWidth + (i > 0 ? letterSpace : 0);
                if (w > maxLineW) maxLineW = w;
            }

            double totalH = Math.Max(lineHeight, lines.Count * lineHeight + 2);
            double desiredW = Math.Min(availW, Math.Ceiling(maxLineW + 4));
            tb.Measure(new Size(availW, totalH));
            return new Size(desiredW, Math.Ceiling(totalH));
        }

        protected override Size ArrangeOverride(Size arrangeSize)
        {
            if (Child != null)
            {
                Child.Opacity = 0;
                Child.Arrange(new Rect(arrangeSize));
            }

            return arrangeSize;
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            if (Child is not TextBlock textBlock)
            {
                base.OnRender(drawingContext);
                return;
            }
            if (textBlock.Visibility != Visibility.Visible || ActualWidth <= 0.5 || ActualHeight <= 0.5)
                return;

            double safeMaxW = Math.Clamp(ActualWidth, 1.0, 100000.0);
            double safeMaxH = Math.Clamp(ActualHeight, 1.0, 100000.0);
            double lineHeight = ResolveLineHeight(textBlock);
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

            Pen? pen = StrokeThickness > 0.05
                ? new Pen(Stroke, StrokeThickness)
                {
                    DashCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round,
                    LineJoin = PenLineJoin.Round,
                    StartLineCap = PenLineCap.Round
                }
                : null;

            // 1) 自定义字间距模式：精准逐字排版 + 完整支持行间距/多色 Run/对齐/描边
            if (LetterSpacing > 0.05)
            {
                var lines = BuildWrappedLines(textBlock, safeMaxW, dpi);
                double letterSpace = Math.Clamp(LetterSpacing, 0.0, 12.0);
                double y = 0;

                foreach (var line in lines)
                {
                    if (line.Count > 0)
                    {
                        double lineW = 0;
                        for (int i = 0; i < line.Count; i++)
                            lineW += line[i].AdvanceWidth + (i > 0 ? letterSpace : 0);

                        double x = textBlock.TextAlignment switch
                        {
                            TextAlignment.Center => Math.Max(0, (safeMaxW - lineW) / 2.0),
                            TextAlignment.Right => Math.Max(0, safeMaxW - lineW),
                            _ => 0
                        };

                        foreach (var g in line)
                        {
                            double glyphY = y + Math.Max(0, (lineHeight - g.Formatted.Height) / 2.0);
                            var pt = new Point(x, glyphY);
                            if (pen != null)
                            {
                                var geo = g.Formatted.BuildGeometry(pt);
                                drawingContext.DrawGeometry(null, pen, geo);
                            }
                            drawingContext.DrawText(g.Formatted, pt);
                            x += g.AdvanceWidth + letterSpace;
                        }
                    }
                    y += lineHeight;
                }
                return;
            }

            // 2) 标准极速排版模式（字间距为 0 时直接用 FormattedText + 自定义行间距）
            var typeface = new Typeface(
                textBlock.FontFamily, textBlock.FontStyle, textBlock.FontWeight, textBlock.FontStretch);

            if (textBlock.Inlines != null && textBlock.Inlines.Count > 0)
            {
                string fullText = string.Concat(textBlock.Inlines.OfType<Run>().Select(r => r.Text ?? string.Empty));
                if (string.IsNullOrEmpty(fullText)) return;

                var formattedText = new FormattedText(
                    fullText,
                    CultureInfo.CurrentUICulture,
                    textBlock.FlowDirection,
                    typeface,
                    textBlock.FontSize,
                    textBlock.Foreground,
                    dpi);

                formattedText.TextAlignment = textBlock.TextAlignment;
                formattedText.Trimming = textBlock.TextTrimming;
                formattedText.LineHeight = lineHeight;
                formattedText.MaxTextWidth = safeMaxW;
                formattedText.MaxTextHeight = safeMaxH;

                int pos = 0;
                foreach (var run in textBlock.Inlines.OfType<Run>())
                {
                    int len = (run.Text ?? string.Empty).Length;
                    if (len == 0) continue;
                    formattedText.SetFontFamily(run.FontFamily ?? textBlock.FontFamily, pos, len);
                    formattedText.SetFontSize(GetValue(run, Run.FontSizeProperty, textBlock.FontSize), pos, len);
                    formattedText.SetFontWeight(GetValue(run, Run.FontWeightProperty, textBlock.FontWeight), pos, len);
                    formattedText.SetFontStyle(GetValue(run, Run.FontStyleProperty, textBlock.FontStyle), pos, len);
                    formattedText.SetFontStretch(GetValue(run, Run.FontStretchProperty, textBlock.FontStretch), pos, len);
                    formattedText.SetForegroundBrush(run.Foreground ?? textBlock.Foreground, pos, len);
                    pos += len;
                }

                if (pen != null)
                {
                    var geometry = formattedText.BuildGeometry(new Point(0, 0));
                    drawingContext.DrawGeometry(null, pen, geometry);
                }
                drawingContext.DrawText(formattedText, new Point(0, 0));
            }
            else
            {
                string txt = textBlock.Text ?? string.Empty;
                if (string.IsNullOrEmpty(txt)) return;

                var formattedText = new FormattedText(
                    txt,
                    CultureInfo.CurrentUICulture,
                    textBlock.FlowDirection,
                    typeface,
                    textBlock.FontSize,
                    textBlock.Foreground,
                    dpi);

                formattedText.TextAlignment = textBlock.TextAlignment;
                formattedText.Trimming = textBlock.TextTrimming;
                formattedText.LineHeight = lineHeight;
                formattedText.MaxTextWidth = safeMaxW;
                formattedText.MaxTextHeight = safeMaxH;

                if (textBlock.TextWrapping == TextWrapping.NoWrap)
                    formattedText.MaxLineCount = 1;

                if (pen != null)
                {
                    var geometry = formattedText.BuildGeometry(new Point(0, 0));
                    drawingContext.DrawGeometry(null, pen, geometry);
                }
                drawingContext.DrawText(formattedText, new Point(0, 0));
            }
        }

        private void RegisterTextBlockListeners(TextBlock textBlock)
        {
            RegisterPropertyListener(textBlock, TextBlock.TextProperty);
            RegisterPropertyListener(textBlock, TextBlock.FontSizeProperty);
            RegisterPropertyListener(textBlock, TextBlock.FontWeightProperty);
            RegisterPropertyListener(textBlock, TextBlock.FontStyleProperty);
            RegisterPropertyListener(textBlock, TextBlock.FontFamilyProperty);
            RegisterPropertyListener(textBlock, TextBlock.FontStretchProperty);
            RegisterPropertyListener(textBlock, TextBlock.ForegroundProperty);
            RegisterPropertyListener(textBlock, TextBlock.TextAlignmentProperty);
            RegisterPropertyListener(textBlock, TextBlock.TextTrimmingProperty);
            RegisterPropertyListener(textBlock, TextBlock.TextWrappingProperty);
            RegisterPropertyListener(textBlock, TextBlock.LineHeightProperty);
        }

        private void UnregisterTextBlockListeners(TextBlock textBlock)
        {
            UnregisterPropertyListener(textBlock, TextBlock.TextProperty);
            UnregisterPropertyListener(textBlock, TextBlock.FontSizeProperty);
            UnregisterPropertyListener(textBlock, TextBlock.FontWeightProperty);
            UnregisterPropertyListener(textBlock, TextBlock.FontStyleProperty);
            UnregisterPropertyListener(textBlock, TextBlock.FontFamilyProperty);
            UnregisterPropertyListener(textBlock, TextBlock.FontStretchProperty);
            UnregisterPropertyListener(textBlock, TextBlock.ForegroundProperty);
            UnregisterPropertyListener(textBlock, TextBlock.TextAlignmentProperty);
            UnregisterPropertyListener(textBlock, TextBlock.TextTrimmingProperty);
            UnregisterPropertyListener(textBlock, TextBlock.TextWrappingProperty);
            UnregisterPropertyListener(textBlock, TextBlock.LineHeightProperty);
        }

        private void RegisterRunListeners(TextBlock textBlock)
        {
            if (textBlock.Inlines == null) return;
            foreach (var run in textBlock.Inlines.OfType<Run>())
            {
                RegisterPropertyListener(run, Run.TextProperty);
                RegisterPropertyListener(run, Run.ForegroundProperty);
                RegisterPropertyListener(run, Run.FontSizeProperty);
                RegisterPropertyListener(run, Run.FontWeightProperty);
                RegisterPropertyListener(run, Run.FontStyleProperty);
                RegisterPropertyListener(run, Run.FontFamilyProperty);
                RegisterPropertyListener(run, Run.FontStretchProperty);
                RegisterPropertyListener(run, Run.TextDecorationsProperty);
            }
        }

        private void UnregisterRunListeners(TextBlock textBlock)
        {
            if (textBlock.Inlines == null) return;
            foreach (var run in textBlock.Inlines.OfType<Run>())
            {
                UnregisterPropertyListener(run, Run.TextProperty);
                UnregisterPropertyListener(run, Run.ForegroundProperty);
                UnregisterPropertyListener(run, Run.FontSizeProperty);
                UnregisterPropertyListener(run, Run.FontWeightProperty);
                UnregisterPropertyListener(run, Run.FontStyleProperty);
                UnregisterPropertyListener(run, Run.FontFamilyProperty);
                UnregisterPropertyListener(run, Run.FontStretchProperty);
                UnregisterPropertyListener(run, Run.TextDecorationsProperty);
            }
        }

        private void RegisterPropertyListener(DependencyObject obj, DependencyProperty property)
        {
            var descriptor = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(
                property, obj.GetType());
            descriptor?.AddValueChanged(obj, OnTextBlockPropertyChanged);
        }

        private void UnregisterPropertyListener(DependencyObject obj, DependencyProperty property)
        {
            var descriptor = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(
                property, obj.GetType());
            descriptor?.RemoveValueChanged(obj, OnTextBlockPropertyChanged);
        }

        private void OnTextBlockPropertyChanged(object? sender, EventArgs e)
        {
            InvalidateMeasure();
            InvalidateVisual();
        }

        private static T GetValue<T>(DependencyObject obj, DependencyProperty property, T fallback)
        {
            return obj.ReadLocalValue(property) != DependencyProperty.UnsetValue
                ? (T)obj.GetValue(property)
                : fallback;
        }
    }
}
