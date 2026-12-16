using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SharedChat;

public partial class MainWindow
{
    private GuidePanel? guide;

    // The full-window tutorial layer owns all input. The cutout and arrow are drawn,
    // not holes in a window, so they cannot pass a click through to the real button.
    private sealed class GuidePanel : Panel
    {
        private readonly GuideStep[] steps;
        private readonly Border card;
        private readonly ScrollViewer content;
        private readonly TextBlock position, heading, body;
        private readonly ProgressBar progress;
        private readonly Brush accent, surface;
        private readonly Brush shade = new SolidColorBrush(System.Windows.Media.Color.FromArgb(153, 17, 20, 42));
        private readonly Action close;
        internal readonly Brush Backdrop;
        internal bool IsTaskGuide { get; }
        internal readonly Button Back, Next, Exercises;
        internal int Index { get; private set; }
        internal int Count => steps.Length;
        internal FrameworkElement Target => steps[Index].Target;
        internal Rect FocusArea { get; private set; }
        internal Rect CardArea { get; private set; }
        private Point origin, tip;

        internal GuidePanel(MainWindow owner, GuideStep[]? taskSteps)
        {
            IsTaskGuide = taskSteps != null;
            steps = taskSteps ?? owner.BuildGuide();
            close = owner.CloseTutorial;
            Backdrop = owner.TutorialLayer.Background;
            Background = Brushes.Transparent;
            accent = owner.Color("Accent");
            surface = owner.Color("Surface");

            var box = new DockPanel();
            void DockChild(UIElement child, Dock side)
            {
                DockPanel.SetDock(child, side);
                box.Children.Add(child);
            }
            var header = new DockPanel();
            var dismiss = new Button
            {
                Style = owner.Look("Bare"), Width = 32, Height = 30,
                ToolTip = L.Pick("Закрыть обучение (Esc)", "Close tutorial (Esc)"),
                Content = new TextBlock { Text = "\uE711", Style = owner.Look("Glyph"), FontSize = 14 }
            };
            AutomationProperties.SetName(dismiss, (string)dismiss.ToolTip);
            dismiss.Click += (_, _) => close();
            DockPanel.SetDock(dismiss, Dock.Right);
            header.Children.Add(dismiss);
            header.Children.Add(new TextBlock
            {
                Text = "\uE7BE", Style = owner.Look("Glyph"), FontSize = 18,
                Foreground = accent, Margin = new Thickness(0, 0, 8, 0)
            });
            position = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = accent };
            header.Children.Add(position);
            DockChild(header, Dock.Top);
            progress = new ProgressBar
            {
                Height = 4, Foreground = accent, Background = owner.Color("Tint"), BorderThickness = new Thickness(0),
                Maximum = Count, Margin = new Thickness(0, 6, 0, 11)
            };
            AutomationProperties.SetName(progress, L.Pick("Шаг обучения", "Tutorial step"));
            DockChild(progress, Dock.Top);

            var controls = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
            Next = new Button { MinWidth = 79, Padding = new Thickness(10, 5, 10, 5), ToolTip = L.Pick("Далее (→)", "Next (→)") };
            Next.Click += (_, _) => Move(1);
            DockPanel.SetDock(Next, Dock.Right);
            controls.Children.Add(Next);
            Back = new Button
            {
                Content = L.Pick("Назад", "Back"), ToolTip = L.Pick("Назад (←)", "Back (←)"),
                Style = owner.Look("Bare"), Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(6, 4, 6, 4)
            };
            Back.Click += (_, _) => Move(-1);
            DockPanel.SetDock(Back, Dock.Right);
            controls.Children.Add(Back);
            Exercises = new Button
            {
                Style = owner.Look("Bare"), Foreground = accent, Padding = new Thickness(3, 5, 3, 5),
                HorizontalAlignment = HorizontalAlignment.Left, Content = L.Pick("Упражнения", "Exercises"),
                ToolTip = L.Pick("Потренируйтесь на примерах", "Practice with sample questions")
            };
            if (IsTaskGuide) Exercises.Visibility = Visibility.Collapsed;
            else Exercises.Click += (_, _) => owner.ShowExercises();
            controls.Children.Add(Exercises);
            DockChild(controls, Dock.Bottom);

            heading = new TextBlock { Style = owner.Look("Title"), FontSize = 20, Margin = new Thickness(0, 0, 0, 7) };
            body = new TextBlock { LineHeight = 21, FontSize = 15 };
            var intro = new TextBlock
            {
                Text = L.Pick("Листайте подсказки кнопкой «Далее». Здесь ничего не отправляется.",
                    "Use “Next” to explore the controls. The tour sends nothing."),
                Foreground = owner.Color("Muted"), FontSize = 13, Margin = new Thickness(0, 9, 0, 0)
            };
            content = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = new StackPanel { Children = { heading, body, intro } }
            };
            box.Children.Add(content);
            card = new Border
            {
                Padding = new Thickness(17, 11, 17, 14), Background = surface, BorderBrush = owner.Color("Outline"),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(17), Child = box
            };
            Children.Add(card);
            AutomationProperties.SetLiveSetting(card, AutomationLiveSetting.Polite);
            LayoutUpdated += (_, _) =>
            {
                // Login controls can move after their scroll viewer processes BringIntoView.
                if (Parent != null && FocusArea != TargetBounds()) InvalidateArrange();
            };
            SizeChanged += (_, _) => Target.BringIntoView();
        }

        internal void Move(int delta)
        {
            if (Index + delta >= Count) { close(); return; }
            Index = Math.Max(0, Index + delta);
            var step = steps[Index];
            position.Text = L.Pick($"Обучение · {Index + 1} из {Count}", $"Tutorial · {Index + 1} of {Count}");
            progress.Value = Index + 1;
            heading.Text = step.Title;
            body.Text = step.Body;
            ((StackPanel)content.Content).Children[2].Visibility = Vis(Index == 0);
            AutomationProperties.SetName(card, $"{position.Text}. {heading.Text}. {body.Text}");
            Back.IsEnabled = Index > 0;
            string finish = IsTaskGuide ? L.Pick("Вернуться", "Return") : L.Pick("Готово", "Done");
            Next.Content = Index == Count - 1 ? finish : L.Pick("Далее", "Next");
            Next.ToolTip = Next.Content + " (→)";
            content.ScrollToTop();
            Next.Focus();
            Target.BringIntoView();
            InvalidateArrange();
        }

        private Rect TargetBounds()
        {
            var rect = new Rect(Target.TranslatePoint(new Point(), this), Target.RenderSize);
            rect.Inflate(4, 4);
            return rect;
        }

        // This overlay never changes window size. Measure the card once the siblings
        // in the main grid have been arranged and the target's position is known.
        protected override Size MeasureOverride(Size availableSize) => new();

        protected override Size ArrangeOverride(Size size)
        {
            const double margin = 12;
            double width = size.Width, height = size.Height;
            var target = FocusArea = TargetBounds();
            double cx = target.X + target.Width / 2, cy = target.Y + target.Height / 2;
            double right = width - target.Right, left = target.Left, below = height - target.Bottom, above = target.Top;
            double gap = width < 780 ? 35 : 45;
            double sideSpace = (IsTaskGuide ? right : Math.Max(left, right)) - gap - margin;
            double verticalSpace = Math.Max(above, below) - gap - margin;
            bool horizontal = sideSpace >= 374 || sideSpace >= 230 && (IsTaskGuide || verticalSpace < 282);
            double w = horizontal ? Math.Min(374, sideSpace) : Math.Min(374, width - margin * 2);
            double maxHeight = horizontal ? height - margin * 2 : verticalSpace;
            // The login screen leaves only about 255 DIPs beside the button at minimum window size.
            bool narrow = w < 300;
            var padding = narrow ? new Thickness(10, 9, 10, 11) : new Thickness(17, 11, 17, 14);
            if (card.Padding != padding) card.Padding = padding;
            Back.Content = narrow && !IsTaskGuide ? "←" : L.Pick("Назад", "Back");
            AutomationProperties.SetName(Back, L.Pick("Назад", "Back"));
            card.Measure(new Size(Math.Max(0, w), Math.Max(0, maxHeight)));
            double h = card.DesiredSize.Height;
            double x, y;
            if (horizontal)
            {
                int sign = IsTaskGuide || right >= left ? 1 : -1;
                x = sign == 1 ? target.Right + gap : target.Left - gap - w;
                y = Math.Clamp(cy - h / 2, margin, Math.Max(margin, height - h - margin));
                double arrowY = Math.Clamp(cy, y + 22, y + Math.Max(22, h - 22));
                origin = new Point(sign == 1 ? x : x + w, arrowY);
                tip = new Point(origin.X - sign * (gap - 8), cy);
            }
            else
            {
                int sign = below >= above ? 1 : -1;
                x = Math.Clamp(cx - w / 2, margin, Math.Max(margin, width - w - margin));
                y = sign == 1 ? target.Bottom + gap : target.Top - gap - h;
                double arrowX = Math.Clamp(cx, x + 22, x + Math.Max(22, w - 22));
                origin = new Point(arrowX, sign == 1 ? y : y + h);
                tip = new Point(cx, origin.Y - sign * (gap - 8));
            }
            CardArea = new Rect(x, y, Math.Max(0, w), h);
            card.Arrange(CardArea);
            InvalidateVisual();
            return size;
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            var ring = new RectangleGeometry(FocusArea, 12, 12);
            var full = new RectangleGeometry(new Rect(RenderSize));
            dc.DrawGeometry(shade, null, new CombinedGeometry(GeometryCombineMode.Exclude, full, ring));

            var direction = tip - origin;
            direction.Normalize();
            var normal = new Vector(-direction.Y, direction.X);
            void Trace(Brush brush, double thickness)
            {
                var pen = new Pen(brush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                dc.DrawGeometry(null, pen, ring);
                dc.DrawLine(pen, origin, tip);
                dc.DrawLine(pen, tip - direction * 11 + normal * 8, tip);
                dc.DrawLine(pen, tip - direction * 11 - normal * 8, tip);
            }
            Trace(surface, 6);
            Trace(accent, 3);
        }
    }

    private void HideGuide()
    {
        if (guide == null) return;
        TutorialLayer.Children.Remove(guide);
        TutorialLayer.Background = guide.Backdrop;
        guide = null;
    }
}
