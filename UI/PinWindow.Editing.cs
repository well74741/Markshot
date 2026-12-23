using System.Globalization;
using System.Windows.Interop;
using System.Windows.Media.Effects;
using System.Windows.Media.Animation;
using Markshot.Annotations;
using Markshot.Services;
using Microsoft.Win32;

namespace Markshot.UI;

// Pin window: editing (annotation tools, input, selection, text / watermark, undo).
public partial class PinWindow
{
    private void InitToolbar()
    {
        Toolbar.SetMode(IsEditor ? AnnotationToolbarMode.Editor : AnnotationToolbarMode.Pin);
        if (!IsEditor)
        {
            Toolbar.EditRequested += OpenInEditor;
            Toolbar.CloseRequested += Close; // the pin's own close button
        }

        Toolbar.ClearRequested += ClearAnnotations;
        Editor.CutoutTarget = Img; // 抠除 holes are see-through
        Editor.CutoutsChanged += () => UpdateFrame(); // ... the shadow plate behind the picture too

        Toolbar.ToolChanged += OnToolbarToolChanged;
        Toolbar.WatermarkToggled += OnWatermarkToggled;
        Toolbar.VariantChanged += OnToolbarVariantChanged;
        Toolbar.SettingsChanged += ApplyToolbarSettings;
        Toolbar.SpotlightDarknessChanged += darkness => AnnotationOps.SetSpotlightDarkness(Editor, _history, darkness, UpdateUndoButtons);
        Toolbar.UndoRequested += Undo;
        Toolbar.RedoRequested += Redo;
        Toolbar.CopyRequested += CopyFromToolbar;
        Toolbar.SaveRequested += Save;
        Toolbar.TranslateRequested += Translate;
        Toolbar.ApplyRequested += FinishPinEditing;
        Toolbar.RefreshUndo(false, false);
        Toolbar.SizeChanged += (_, _) =>
        {
            if (_editMode)
            {
                Dispatcher.BeginInvoke(new Action(PlaceToolbar), DispatcherPriority.Loaded);
            }
        };

        _tool = AnnotationTool.None;
        Toolbar.SetTool(AnnotationTool.None);
        Toolbar.SetSelection(null);
        InputLayer.IsHitTestVisible = false;
        InputLayer.Cursor = Cursors.Arrow;
    }

    private void OnToolbarToolChanged(AnnotationTool tool)
    {
        if (tool == AnnotationTool.Spotlight && Editor.Items.OfType<SpotlightAnnotation>().FirstOrDefault() is { } existingSpot)
        {
            Toolbar.ShowSpotlightDarkness(existingSpot.Darkness); // one darkness for the picture
        }

        _textEditor.Commit();
        _watermarkOff = false; // choosing the watermark tool means: show one
        _tool = tool;
        _thickness = Toolbar.Thickness;
        ClearSelection();
        ClearAnnotationHover();
        Toolbar.SetSelection(null);
        var active = tool is not AnnotationTool.None and not AnnotationTool.Select;
        InputLayer.IsHitTestVisible = active;
        InputLayer.Cursor = active ? ToolCursors.Get(tool, _thickness, _color, CursorScale, _number) : Cursors.Arrow;
        ActivateWatermarkIfNeeded();
    }

    private void OnToolbarVariantChanged(AnnotationTool tool)
    {
        // A selected element of that button switches to the picked style.
        if (_selected != null && AnnotationOps.CanConvert(_selected, tool))
        {
            ConvertSelected(tool);
            return;
        }

        if (!AnnotationOps.SameVariantFamily(_tool, tool))
        {
            OnToolbarToolChanged(tool);
            return;
        }

        _tool = tool;
        _thickness = Toolbar.Thickness;
        var active = tool is not AnnotationTool.None and not AnnotationTool.Select;
        InputLayer.IsHitTestVisible = active;
        InputLayer.Cursor = active ? ToolCursors.Get(tool, _thickness, _color, CursorScale, _number) : Cursors.Arrow;
        ClearAnnotationHover();
        ActivateWatermarkIfNeeded();
    }

    /// <summary>The watermark tool works on the canvas-wide watermark, creating it on first use.</summary>
    private void ActivateWatermarkIfNeeded()
    {
        if (_tool != AnnotationTool.Watermark)
        {
            Editor.HoverWatermark = null;
            return;
        }

        var canvas = new Rect(0, 0, _baseImage.PixelWidth, _baseImage.PixelHeight);
        if (_watermarkOff)
        {
            Toolbar.SetWatermarkOn(AnnotationOps.FindWatermark(Editor.Items) != null);
            return;
        }

        var watermark = AnnotationOps.EnsureWatermark(Editor.Items, canvas, Toolbar, _history);
        Toolbar.SyncFrom(watermark);
        Toolbar.SetWatermarkOn(true);
        UpdateUndoButtons();
        Editor.InvalidateVisual();
    }

    private bool _watermarkOff;

    /// <summary>The watermark switch: off takes the watermark away (undoable), on brings one back.</summary>
    private void OnWatermarkToggled(bool on)
    {
        _watermarkOff = !on;
        if (!on && AnnotationOps.FindWatermark(Editor.Items) is { } watermark)
        {
            _history.Checkpoint(Editor.Items);
            Editor.Items.Remove(watermark);
            Editor.HoverWatermark = null;
            UpdateUndoButtons();
            Editor.InvalidateVisual();
            return;
        }

        ActivateWatermarkIfNeeded();
    }

    private void ApplyToolbarSettings()
    {
        _color = Toolbar.Color;
        _thickness = Toolbar.Thickness;
        _fill = Toolbar.FillEnabled;
        _corner = Toolbar.CornerRadius;
        if (_tool is not AnnotationTool.None and not AnnotationTool.Select)
        {
            InputLayer.Cursor = ToolCursors.Get(_tool, _thickness, _color, CursorScale, _number);
        }

        // Highlighter transparency is one setting for every highlighter stroke on the canvas.
        if (_tool == AnnotationTool.Highlighter || _selected is PenAnnotation { Highlight: true } and not CutoutAnnotation and not PolylineAnnotation)
        {
            var targetOpacity = Math.Clamp(Toolbar.HighlighterOpacity, 0.05, 1);
            var strokes = Editor.Items.Where(PenAnnotation.IsHighlighter).ToList();
            if (strokes.Any(stroke => Math.Abs(stroke.HighlighterOpacity - targetOpacity) > 0.0001))
            {
                _history.CheckpointCoalesced(Editor.Items, _selected ?? (object)"highlighter-opacity");
                foreach (var stroke in strokes)
                {
                    stroke.HighlighterOpacity = targetOpacity;
                }

                UpdateUndoButtons();
                Editor.InvalidateVisual();
            }
        }

        if (_textEditor.Target is { } editing)
        {
            AnnotationStyler.Apply(editing, Toolbar, MosaicSource);
            _textEditor.MarkDirty();
            _textEditor.Refresh();
            return;
        }

        if (_tool == AnnotationTool.Watermark && AnnotationOps.FindWatermark(Editor.Items) is { } watermark)
        {
            _history.CheckpointCoalesced(Editor.Items, watermark);
            AnnotationStyler.Apply(watermark, Toolbar, MosaicSource);
            UpdateUndoButtons();
            Editor.InvalidateVisual();
            return;
        }

        if (_selected == null || !CanModifyElement(_selected))
        {
            return;
        }

        _history.CheckpointCoalesced(Editor.Items, _selected);
        AnnotationStyler.Apply(_selected, Toolbar, MosaicSource);
        UpdateUndoButtons();
        Editor.InvalidateVisual();
    }

    private PenEyedropper _eyedropper = null!;

    /// <summary>What a mosaic blurs: the picture under the annotations (the editor: its picture elements).</summary>
    private protected virtual BitmapSource MosaicSource => _baseImage;

    /// <summary>Editor: a picture copied in Windows (newer than a copied element, or <paramref name="force"/>d) becomes a picture element.</summary>
    private protected bool PastePicture(bool force = false)
    {
        if (!IsEditor || (!force && !AnnotationClipboard.SystemClipboardIsNewer) || ClipboardService.TryGetImage() is not { } picture)
        {
            return false;
        }

        if (AcceptPastedPicture(picture))
        {
            return true;
        }

        var image = ImageOps.Normalize(picture);
        double w = image.PixelWidth, h = image.PixelHeight, cw = _baseImage.PixelWidth, ch = _baseImage.PixelHeight;
        var fit = Math.Min(1, Math.Min(cw * 0.8 / w, ch * 0.8 / h));
        var size = new Size(Math.Max(1, w * fit), Math.Max(1, h * fit));
        var element = new ImageAnnotation { Image = image, Rect = new Rect((cw - size.Width) / 2, (ch - size.Height) / 2, size.Width, size.Height) };
        var depth = _history.Depth;
        _history.Checkpoint(Editor.Items);
        Editor.Items.Add(element);
        UpdateUndoButtons();
        SetTool(AnnotationTool.None);
        SelectAnnotation(element);
        Editor.InvalidateVisual();
        OnPasted(element, depth);
        return true;
    }

    private protected virtual bool AcceptPastedPicture(BitmapSource picture) => false;

    private Rect _moveOrigin;
    private Point _movePress;

    private protected void BeginMoveSnap(Point? pointer = null)
    {
        _moveOrigin = _selected!.Bounds;
        _movePress = pointer ?? _pressPoint;
    }

    private protected void MoveSelectedWithSnap(Point point) => MoveSelectedTo(point);

    /// <summary>Shift keeps a move 横平竖直: the larger direction wins, the other stays put.</summary>
    internal static (double Dx, double Dy) LockToAxis(double dx, double dy, bool shift)
    {
        if (!shift)
        {
            return (dx, dy);
        }

        return Math.Abs(dx) >= Math.Abs(dy) ? (dx, 0) : (0, dy);
    }

    /// <summary>The selected element follows the pointer from where the drag began (the editor snaps it).
    /// Shift locks the move to one axis (like the pin): it combines with the other keys freely.</summary>
    private void MoveSelectedTo(Point point)
    {
        var (dx, dy) = LockToAxis(point.X - _movePress.X, point.Y - _movePress.Y,
            (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
        var wanted = new Rect(_moveOrigin.X + dx, _moveOrigin.Y + dy, _moveOrigin.Width, _moveOrigin.Height);
        var place = SnapMove(_selected!, wanted);
        var now = _selected!.Bounds;
        _selected.Translate(place.X - now.X, place.Y - now.Y);
    }

    /// <summary>Where a moved element goes (the editor's 吸附); the pin leaves it where the pointer puts it.</summary>
    private protected virtual Point SnapMove(Annotation moving, Rect wanted) => wanted.TopLeft;

    /// <summary>Something was pasted (<paramref name="depth"/>: the undo depth before it).</summary>
    private protected virtual void OnPasted(Annotation element, int depth)
    {
    }

    private protected void PasteAnnotation()
    {
        // A group copied as elements pastes as elements (never the composed canvas picture,
        // even when the system clipboard holds a newer picture).
        if (!AnnotationClipboard.HasGroup && PastePicture())
        {
            return;
        }

        var pasted = AnnotationClipboard.PasteGroup(new Rect(0, 0, _baseImage.PixelWidth, _baseImage.PixelHeight));
        if (pasted.Count == 0)
        {
            return;
        }

        var depth = _history.Depth;
        _history.Checkpoint(Editor.Items);
        foreach (var item in pasted.OfType<MosaicAnnotation>())
        {
            MosaicBuilder.Rebuild(item, MosaicSource);
        }

        Editor.Items.AddRange(pasted);
        _number += pasted.Count(item => item is NumberAnnotation);
        UpdateUndoButtons();
        if (pasted.Count == 1)
        {
            SelectQuietly(pasted[0]);
            OnPasted(pasted[0], depth);
        }
        else
        {
            PasteGroupSelection(pasted);
            OnPasted(pasted[0], depth);
        }
    }

    /// <summary>A pasted group is selected together (the editor); the pin keeps its single selection.</summary>
    private protected virtual void PasteGroupSelection(IReadOnlyList<Annotation> pasted)
    {
        SelectQuietly(pasted[0]);
    }

    /// <summary>The editor's 多选 is copied as elements (true = handled here).</summary>
    private protected virtual bool CopySelectionOrCanvas() => false;

    private void ConvertSelected(AnnotationTool variant)
    {
        if (_selected == null)
        {
            return;
        }

        var old = _selected;
        Annotation? replacement = null;

        switch (old, variant)
        {
            case (RectAnnotation rect, AnnotationTool.Ellipse):
                replacement = new EllipseAnnotation
                {
                    Rect = rect.Rect, Color = rect.Color, Thickness = rect.Thickness, Fill = rect.Fill
                };
                break;
            case (EllipseAnnotation ellipse, AnnotationTool.Rectangle):
                replacement = new RectAnnotation
                {
                    Rect = ellipse.Rect, Color = ellipse.Color, Thickness = ellipse.Thickness,
                    Fill = ellipse.Fill, CornerRadius = _corner
                };
                break;
            case (LineAnnotation line, AnnotationTool.Arrow):
                replacement = new ArrowAnnotation
                {
                    Start = line.Start, End = line.End, Color = line.Color, Thickness = line.Thickness, Style = Toolbar.ArrowStyle
                };
                break;
            case (ArrowAnnotation arrow, AnnotationTool.Line):
                replacement = new LineAnnotation
                {
                    Start = arrow.Start, End = arrow.End, Color = arrow.Color, Thickness = arrow.Thickness
                };
                break;
            case (PenAnnotation pen, AnnotationTool.Pen):
                pen.Highlight = false;
                SelectAnnotation(pen);
                return;
            case (PenAnnotation pen, AnnotationTool.Highlighter):
                pen.Highlight = true;
                pen.HighlighterOpacity = Toolbar.HighlighterOpacity;
                SelectAnnotation(pen);
                return;
        }

        if (replacement == null)
        {
            return;
        }

        replacement.Fill = _fill;
        replacement.CornerRadius = _corner;
        replacement.Opacity = old.Opacity;
        replacement.Rotation = old.Rotation;
        replacement.ElementAdjustment = old.ElementAdjustment;
        replacement.ShadowSize = old.ShadowSize;
        replacement.BorderWidth = old.BorderWidth;
        replacement.BorderColor = old.BorderColor;
        var index = Editor.Items.IndexOf(old);
        if (index < 0)
        {
            return;
        }

        _history.Checkpoint(Editor.Items);
        UpdateUndoButtons();

        Editor.Items[index] = replacement;
        if (_tool is not AnnotationTool.None and not AnnotationTool.Select)
        {
            // Drawing with the button: keep drawing in the new style, the element stays selected.
            _tool = variant;
            Toolbar.SetTool(variant);
            InputLayer.Cursor = ToolCursors.Get(variant, _thickness, _color, CursorScale, _number);
            SelectQuietly(replacement);
            _freshSelection = replacement;
            return;
        }

        _selected = replacement;
        Editor.Selected = replacement;
        Toolbar.SetTool(AnnotationTool.Select);
        Toolbar.SetSelection(replacement);
        Toolbar.SetColor(replacement.Color);
        Toolbar.SetThickness(replacement.Thickness);
        Toolbar.SetFill(replacement.Fill);
        Toolbar.SetCorner(replacement.CornerRadius);
        Editor.InvalidateVisual();
    }

    private void ToggleEditing()
    {
        if (_editMode)
        {
            ExitEditMode(true);
        }
        else
        {
            EnterEditMode();
        }
    }

    private protected void EnterEditMode()
    {
        if (_editMode || _locked || _clickThrough)
        {
            return;
        }

        if (IsMoving)
        {
            // A moving picture is pinned as it is (turn / flip / zoom / opacity), not annotated.
            ShowPinStatus("动图贴图不支持批注（可旋转、翻转、缩放）", TimeSpan.FromSeconds(1.6));
            return;
        }

        _editMode = true;
        TextLayer.ClearSelection();
        TextLayer.Visibility = Visibility.Collapsed;
        _active = null;
        _selected = null;
        Editor.Preview = null;
        Editor.Selected = null;
        Editor.Source = _baseImage;
        Img.Source = _baseImage;
        Editor.Scale = 1.0 / _zoom;
        Editor.Visibility = Visibility.Visible;
        InputLayer.Visibility = Visibility.Visible;
        // Reset the tool while the toolbar is hidden, so it opens in its final shape.
        SetTool(AnnotationTool.None);
        Toolbar.SetSelection(null);
        if (Motion.IsHiding(Toolbar))
        {
            Motion.PopIn(Toolbar, duration: Motion.Bar); // still fading out: turn around from where it is
        }

        Toolbar.Visibility = Visibility.Visible;
        ShowToolbarWindow();
        UpdateUndoButtons();
        ApplyBounds();
        InputLayer.Focus();
        UpdateAnimation(); // annotating: the still first frame
    }

    /// <summary>编辑: the image editor opens on this pin (image and editable annotations); re-pinning from there replaces it.</summary>
    private void OpenInEditor()
    {
        ExitEditMode(true);
        ((App)Application.Current).OpenEditor(_baseImage, annotations: Editor.Items.Select(item => item.Clone()).ToList(), sourcePin: this);
        _parked = true;
        LeaveGroup();
        Hide();
    }

    /// <summary>Back on the screen after the editor it went into was closed.</summary>
    public void ShowAgain()
    {
        _parked = false;
        if (!_fadingOut)
        {
            Show();
            ApplyBounds();
        }
    }

    private void ExitEditMode(bool apply)
    {
        if (!_editMode || IsEditor)
        {
            return;
        }

        FinishPolyline();
        if (_active != null)
        {
            CommitAnnotation();
        }

        _textEditor.Commit();
        CommitWatermark();
        if (apply)
        {
            var edited = ComposeEditedImage();
            SourceImage = edited;
            Img.Source = edited;
            _pixelWidth = edited.PixelWidth;
            _pixelHeight = edited.PixelHeight;
        }

        _editMode = false;
        _active = null;
        _selected = null;
        Editor.Preview = null;
        Editor.Selected = null;
        Editor.Visibility = Visibility.Collapsed;
        InputLayer.Visibility = Visibility.Collapsed;
        Motion.PopOut(Toolbar, duration: Motion.Bar, completed: () =>
        {
            if (!_editMode)
            {
                _toolbarWindow?.Hide();
            }
        });
        // The steps stay: the next edit session can still undo them (from the capture on).
        UpdateUndoButtons();
        ApplyBounds();
        TextLayer.Visibility = Visibility.Visible;
        if (apply)
        {
            RefreshTextLayer();
        }

        UpdateAnimation(); // nothing drawn on it: it moves again
        // The holes are in the picture now: no clip on it (it cut the shadow away), the shadow traces the shape.
        Editor.ReleaseCutoutTarget();
        UpdateFrame();
    }

    /// <summary>The active pin always has somewhere for the keys to go (with nothing focused WPF drops them).</summary>
    private void EnsureKeyboard()
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!IsActive || IsKeyboardFocusWithin || KeysBelongToUi)
            {
                return;
            }

            if (!_editMode || !InputLayer.Focus())
            {
                Keyboard.Focus(this);
            }
        }), DispatcherPriority.Input);
    }

    // Pin-only copy boundary: tests replace it instead of reading / writing the user's clipboard.
    private static Func<BitmapSource, bool> CopyPinImage = ClipboardService.CopyImage;

    /// <summary>The toolbar's copy applies the annotations and folds the bar only after a successful copy.</summary>
    private void CopyFromToolbar()
    {
        if (IsEditor)
        {
            Copy(); // the image editor keeps its toolbar and its own virtual copy behaviour
            return;
        }

        FinishPolyline();
        if (_active != null)
        {
            CommitAnnotation();
        }

        _textEditor.Commit();
        CommitWatermark();
        if (!CopyPinImage(CurrentImage))
        {
            ShowPinStatus("复制失败：剪贴板被其他程序占用，请重试", TimeSpan.FromSeconds(3));
            return;
        }

        FinishPinEditing(); // keep the pin; Space can bring the bar back, with undo steps intact
    }

    private void FinishPinEditing()
    {
        ExitEditMode(true);
        // The bar never activates: the pin takes the keys back, or Space could not bring the bar up again.
        if (!IsActive)
        {
            Activate();
        }

        Keyboard.Focus(this);
    }

    /// <summary>Copies what the pin shows (annotations included) and closes it; it stays when the clipboard is busy.</summary>
    private void CopyAndClosePin()
    {
        if (!ClipboardService.CopyImage(CurrentImage))
        {
            ShowPinStatus("复制失败：剪贴板被其他程序占用，请重试", TimeSpan.FromSeconds(3));
            return;
        }

        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }

        Close();
    }

    private int _quickDepth;

    /// <summary>Is the pointer on it (replaceable in tests: their windows lie off screen).</summary>
    private static Func<UIElement, bool> PointerOver = element => element.IsMouseOver;

    /// <summary>快速双击 (setting): whatever tool is in hand, a double-click on the pin copies and closes it.</summary>
    private void OnQuickDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (IsEditor)
        {
            return;
        }

        if (e.ClickCount == 1)
        {
            _quickDepth = _history.Depth;
            return;
        }

        if (e.ClickCount != 2 || App.Config?.QuickDoubleClickCopy != true || _locked || _clickThrough ||
            (_editMode && _tool == AnnotationTool.Text) || // the text tool's double-click makes a new text
            PenEyedropper.AltDown || !PointerOver(ImageHost))
        {
            return;
        }

        // A text being typed stays in charge of its clicks; the empty box the first click just opened does not.
        if (e.OriginalSource is DependencyObject source && (IsInsideElement(source, WatermarkEditor) || (IsInsideElement(source, TextEditor) && TextEditor.Text.Length > 0)))
        {
            return;
        }

        QuickCopyAndClose();
        e.Handled = true;
    }

    /// <summary>Drops what the double-click's first click drew, copies, closes.</summary>
    private void QuickCopyAndClose()
    {
        _textEditor.Commit();
        DropPolyline();
        while (_history.Depth > _quickDepth && _history.CanUndo)
        {
            _history.Undo(Editor.Items);
        }

        CopyAndClosePin();
    }

    private static bool IsInsideElement(DependencyObject? element, DependencyObject container)
    {
        while (element != null)
        {
            if (ReferenceEquals(element, container))
            {
                return true;
            }

            element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        }

        return false;
    }

    /// <summary>Shift + wheel with the pen (or a selected pen stroke): its 软边.</summary>
    private protected bool SoftnessWheel(int delta)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Shift) == 0 || !_editMode || _active != null)
        {
            return false;
        }

        var pen = _selected != null ? AnnotationOps.HasSoftEdge(_selected) : PenEyedropper.IsPen(_tool) || _tool == AnnotationTool.Eraser;
        if (pen)
        {
            Toolbar.NudgeSoftness(delta);
        }

        return pen;
    }

    private protected virtual BitmapSource ComposeEditedImage()
    {
        FinishPolyline();
        if (Editor.Items.Count == 0)
        {
            return _baseImage;
        }

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            // Rounded pins keep their corners transparent, annotations included. 抠除 holes cut the picture and the
            // elements under them (not those drawn later).
            var canvas = new RectangleGeometry(new Rect(0, 0, _baseImage.PixelWidth, _baseImage.PixelHeight), CornerRadius, CornerRadius);
            dc.PushClip(canvas);
            dc.PushClip(Cutouts.Exclude(Editor.Items, canvas));
            dc.DrawImage(_baseImage, new Rect(0, 0, _baseImage.PixelWidth, _baseImage.PixelHeight));
            dc.Pop();
            AnnotationEditor.DrawLayers(dc, Editor.Items);
            dc.Pop();
        }

        var bitmap = new RenderTargetBitmap(
            _baseImage.PixelWidth, _baseImage.PixelHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>Rotate / resize / E-rotate / R-scale of the selected element. True when it consumed the move.</summary>
    private bool TransformSelected(Point point)
    {
        if (_selected == null || !CanModifyElement(_selected))
        {
            return false;
        }

        if (_duplicateSource != null && _movingSelected && (_dragRotate || _dragScale))
        {
            if ((point - _pressPoint).Length * _zoom < 3) return true;
            CommitDuplicateDrag();
            _dragMoved = true;
        }

        if ((_rotatingAnnotation || _resizingAnnotation) && !_transformStarted)
        {
            // A click on a handle / grip without a real drag changes nothing.
            if ((point - _transformPress).Length * _zoom < 3)
            {
                return true;
            }

            _transformStarted = true;
        }

        if (_rotatingAnnotation || _resizingAnnotation || (_movingSelected && (_dragRotate || _dragScale)))
        {
            _history.CommitArmed();
            UpdateUndoButtons();
        }

        if (_rotatingAnnotation || (_movingSelected && _dragRotate))
        {
            var angle = Math.Atan2(point.Y - _annotationCenter.Y, point.X - _annotationCenter.X) * 180 / Math.PI;
            var rotation = _annotationStartRotation + angle - _annotationRotateStartAngle;
            if (IsShiftDown)
            {
                rotation = Math.Round(rotation / 15) * 15;
            }

            _selected.Rotation = ((rotation + 180) % 360 + 360) % 360 - 180;
            Editor.InvalidateVisual();
            return true;
        }

        if (_resizingAnnotation)
        {
            if (_annotationHandle >= AnnotationEditor.PointHandleBase)
            {
                // A point handle: an end turns / stretches it, a bend bends it.
                _selected.MovePointHandle(_annotationHandle - AnnotationEditor.PointHandleBase, point);
                Editor.InvalidateVisual();
                return true;
            }

            // Past the opposite side it turns over (mirrored).
            AnnotationOps.ResizeThrough(_selected, _annotationStartBounds, _annotationHandle, point + _resizeGrab,
                // A picture's corners keep its ratio (Shift frees them), like the 调节框.
                _selected is ImageAnnotation ? (_annotationHandle % 2 == 0) != IsShiftDown : IsShiftDown, ref _resizeFlip);
            Editor.InvalidateVisual();
            return true;
        }

        if (_movingSelected && _dragScale)
        {
            var center = new Point(
                _dragScaleBounds.X + _dragScaleBounds.Width / 2,
                _dragScaleBounds.Y + _dragScaleBounds.Height / 2);
            var startDistance = Math.Max(1, (_dragScalePointer - center).Length);
            var factor = Math.Max(0.05, (point - center).Length / startDistance);
            AnnotationOps.Resize(_selected, AnnotationOps.ScaleAround(_dragScaleBounds, center, factor), 4);
            Editor.InvalidateVisual();
            return true;
        }

        return false;
    }

    private void OnEditKeyDown(KeyEventArgs e)
    {
        var key = AnnotationOps.RealKey(e);
        var control = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        if (IsEditor && EditorKey(key, control))
        {
            e.Handled = true;
            return;
        }

        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        if (_polyline != null)
        {
            e.Handled = PolylineKey(key);
            return;
        }

        // While a selected element is being dragged, E rotates and R scales it;
        // every other key belongs to the drag and must not switch tools.
        if (_movingSelected || _resizingAnnotation || _rotatingAnnotation || _textPress != null)
        {
            if (key == Key.E && _movingSelected && !_dragRotate && _selected != null)
            {
                var bounds = _selected.Bounds;
                _annotationCenter = new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
                _annotationStartRotation = _selected.Rotation;
                _annotationRotateStartAngle = Math.Atan2(_lastPoint.Y - _annotationCenter.Y,
                    _lastPoint.X - _annotationCenter.X) * 180 / Math.PI;
                _dragScale = false;
                _dragRotate = true;
            }
            else if (key == Key.R && _movingSelected && !_dragScale && _selected != null)
            {
                _dragScaleBounds = _selected.Bounds;
                _dragScalePointer = _lastPoint;
                _dragRotate = false;
                _dragScale = true;
            }

            if (!AnnotationOps.IsModifier(key))
            {
                e.Handled = true;
            }

            return;
        }

        // While drawing: Space moves the element, E rotates it about its start
        // point, Shift/Ctrl refresh the constrained shape immediately.
        if (_gesture != null)
        {
            if (key == Key.Space)
            {
                _gesture.BeginMove();
                InputLayer.Cursor = Cursors.SizeAll;
            }
            else if (key == Key.E)
            {
                _gesture.BeginRotate();
            }
            else if (AnnotationOps.IsModifier(key))
            {
                _gesture.Move(_gesture.LastPointer, shift, control, CreationGesture.AltHeld);
                Editor.InvalidateVisual();
                return;
            }

            e.Handled = true;
            return;
        }

        if (!control && (Keyboard.Modifiers & ModifierKeys.Alt) == 0 &&
            ToolHotkeys.TryMap(key, App.Config, out var toolShortcut))
        {
            SetTool(Toolbar.ChoiceFor(toolShortcut));
            e.Handled = true;
            return;
        }

        if (key == Key.Tab && !control)
        {
            var current = _selected != null && _tool is AnnotationTool.None or AnnotationTool.Select
                ? AnnotationOps.ToolOf(_selected)
                : _tool;
            if (AnnotationOps.NextVariant(current) is { } next)
            {
                Toolbar.PickVariant(next);
            }

            e.Handled = true;
            return;
        }

        if (control && key == Key.C)
        {
            if (CopySelectionOrCanvas())
            {
                e.Handled = true;
                return;
            }

            if (_selected != null && AnnotationClipboard.CanCopy(_selected))
            {
                AnnotationClipboard.Copy(_selected);
            }
            else
            {
                ClipboardService.CopyImage(ComposeEditedImage());
            }

            e.Handled = true;
            return;
        }

        if (control && key == Key.V && (AnnotationClipboard.HasContent || (IsEditor && ClipboardService.HasImage)))
        {
            PasteAnnotation();
            e.Handled = true;
            return;
        }

        if (key is Key.Delete or Key.Back && _selected == null && _tool == AnnotationTool.Watermark &&
            AnnotationOps.FindWatermark(Editor.Items) is { } watermarkToDelete)
        {
            _history.Checkpoint(Editor.Items);
            Editor.Items.Remove(watermarkToDelete);
            Editor.HoverWatermark = null;
            SetTool(AnnotationTool.Select);
            UpdateUndoButtons();
            Editor.InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (key == Key.Escape)
        {
            if (_selected != null)
            {
                ClearSelection();
            }
            else
            {
                ExitEditMode(true);
            }

            e.Handled = true;
            return;
        }

        if (key == Key.Space)
        {
            _spaceExitGuard = true;

            ExitEditMode(true);
            e.Handled = true;
            return;
        }

        // Z / Shift+Z (built in) and Ctrl+Z / Ctrl+Shift+Z: undo / redo.
        if (key == Key.Z && (Keyboard.Modifiers & ModifierKeys.Alt) == 0)
        {
            if (shift)
            {
                Redo();
            }
            else
            {
                Undo();
            }

            e.Handled = true;
            return;
        }

        if (control && key == Key.Y)
        {
            Redo();
            e.Handled = true;
            return;
        }

        if (control && key == Key.S)
        {
            ExitEditMode(true);
            e.Handled = true;
            return;
        }

        if (!control && key == Key.V)
        {
            SetTool(AnnotationTool.Select);
            e.Handled = true;
            return;
        }

        if (shift && key >= Key.D1 && key <= Key.D9)
        {
            SetTool(key switch
            {
                Key.D1 => AnnotationTool.Rectangle,
                Key.D2 => AnnotationTool.Line,
                Key.D3 => AnnotationTool.Arrow,
                Key.D4 => AnnotationTool.Number,
                Key.D5 => AnnotationTool.Pen,
                Key.D6 => AnnotationTool.Highlighter,
                Key.D7 => AnnotationTool.Mosaic,
                Key.D8 => AnnotationTool.Text,
                Key.D9 => AnnotationTool.Eraser,
                _ => AnnotationTool.Select
            });
            e.Handled = true;
            return;
        }

        if (control && key == Key.B && _selected is TextAnnotation)
        {
            Toolbar.ToggleBold();
            e.Handled = true;
            return;
        }

        if (_selected != null && CanModifyElement(_selected) && key is Key.Delete or Key.Back)
        {
            _history.Checkpoint(Editor.Items);
            Editor.Items.Remove(_selected);
            ClearSelection();
            UpdateUndoButtons();
            e.Handled = true;
            return;
        }

        if (_selected != null && CanModifyElement(_selected) && key is Key.Left or Key.Right or Key.Up or Key.Down)
        {
            var amount = shift ? 10.0 : 1.0;
            var dx = key == Key.Left ? -amount : key == Key.Right ? amount : 0;
            var dy = key == Key.Up ? -amount : key == Key.Down ? amount : 0;
            _history.CheckpointCoalesced(Editor.Items, ("nudge", _selected));
            _selected.Translate(dx, dy);
            UpdateUndoButtons();
            Editor.InvalidateVisual();
            e.Handled = true;
        }
    }

    private protected void SetTool(AnnotationTool tool)
    {
        FinishPolyline();
        _textEditor.Commit();
        _tool = tool;
        Toolbar.SetTool(tool);
        if (tool != AnnotationTool.Select && tool != AnnotationTool.None)
        {
            ClearSelection();
        }
        else if (_selected != null)
        {
            Toolbar.SetSelection(_selected);
        }

        var active = tool is not AnnotationTool.None and not AnnotationTool.Select;
        InputLayer.IsHitTestVisible = active;
        InputLayer.Cursor = active ? ToolCursors.Get(tool, _thickness, _color, CursorScale, _number) : Cursors.Arrow;
        ClearAnnotationHover();
    }

    /// <summary>The capture's undo steps (in this pin's space): Ctrl+Z in the pin goes on from there.</summary>
    public virtual void AdoptHistory(AnnotationHistory history)
    {
        _history.Adopt(history);
        UpdateUndoButtons();
    }

    private protected void Undo() => ApplyHistory(_history.Undo);

    private protected void Redo() => ApplyHistory(_history.Redo);

    /// <summary>Right before an undo / redo step (the editor ends a colour preview there).</summary>
    private protected virtual bool CanModifyElement(Annotation item) => !item.Protected;
    private protected virtual void ElementsChanged() { }

    private protected virtual void BeforeHistory()
    {
    }

    private void ApplyHistory(Func<List<Annotation>, bool> step)
    {
        BeforeHistory();
        _textEditor.Commit();
        ClearSelection();
        if (!step(Editor.Items))
        {
            return;
        }

        _number = Editor.Items.OfType<NumberAnnotation>().Select(n => n.Number).DefaultIfEmpty(0).Max() + 1;
        ElementsChanged();
        UpdateUndoButtons();
        Editor.InvalidateVisual();
    }

    private protected void UpdateUndoButtons()
    {
        Toolbar.RefreshUndo(_history.CanUndo, _history.CanRedo);
        Toolbar.SetCanClear(Editor.Items.Any(item => item is not ImageAnnotation));
    }

    private Point ToPixels(Point dip) => new(dip.X / _zoom, dip.Y / _zoom);

    private protected bool IsDrawingToolActive => _editMode && InputLayer.IsHitTestVisible && !_textEditor.IsActive &&
        _tool is not (AnnotationTool.None or AnnotationTool.Select or AnnotationTool.Text or AnnotationTool.Watermark);

    private protected void Input_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var point = ToPixels(e.GetPosition(InputLayer));
        // Every drag measures from this press (a move used the press that drew the element: it jumped by that much).
        _pressPoint = point;
        if (PenEyedropper.IsPen(_tool) && PenEyedropper.AltDown)
        {
            // 吸色: Alt + click with the pen takes the colour under the cross.
            if (_eyedropper.Pick(point) is { } picked)
            {
                Toolbar.PickColor(picked);
            }

            e.Handled = true;
            return;
        }

        if (e.ClickCount == 1 && !_textEditor.IsActive && (Keyboard.Modifiers & ModifierKeys.Alt) != 0 && BeginDuplicateDrag(point))
        {
            e.Handled = true;
            return;
        }

        if (_textEditor.Target is { } editingText)
        {
            // The frame of the text being typed moves / resizes / rotates it; typing continues.
            if (_textEditor.TryBeginFrameDrag(point))
            {
                e.Handled = true;
                return;
            }

            _textEditor.Commit();

            if (!(_tool == AnnotationTool.Text && HitAnnotation(point) is TextAnnotation other &&
                  !ReferenceEquals(other, editingText)))
            {
                e.Handled = true;
                return;
            }
        }

        if (_polyline != null)
        {
            // Each click is a corner; a double-click ends the line.
            if (e.ClickCount == 2)
            {
                FinishPolyline();
            }
            else
            {
                _polyline.Press(point, IsShiftDown);
                InputLayer.CaptureMouse(); // dragging from here draws the next segment
            }

            Editor.InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (_selected != null)
        {
            var frame = AnnotationOps.SelectionHit(_selected, IsFreshSelection, _tool, point, 1 / _zoom);
            if (frame.IsHandle || frame.Rotate || (frame.Inside && _selected is TextAnnotation && _tool == AnnotationTool.Text))
            {
                TryBeginAnnotationTransform(point);
                _pendingTextClick = _movingSelected && _selected is TextAnnotation;
                _dragMoved = false;
                _pressPoint = point;
                _history.Arm(Editor.Items);
                InputLayer.CaptureMouse();
                e.Handled = true;
                return;
            }
        }

        Focus();
        CommitWatermark();

        _lastPoint = point;

        if (_tool == AnnotationTool.Watermark)
        {
            if (e.ClickCount == 2 && AnnotationOps.FindWatermark(Editor.Items) is { } watermark &&
                watermark.HitTest(point, 4 / _zoom))
            {
                BeginWatermarkEdit(watermark);
            }
            else if (AnnotationOps.FindWatermark(Editor.Items) is { } dragged)
            {
                // Press and drag moves the watermark pattern.
                _draggingWatermark = dragged;
                _watermarkLast = point;
                _pressPoint = point;
                _dragMoved = false;
                _history.Arm(Editor.Items);
                InputLayer.CaptureMouse();
            }

            e.Handled = true;
            return;
        }

        if (_tool == AnnotationTool.Text)
        {
            if (HitAnnotation(point) is TextAnnotation pressed)
            {
                BeginTextPress(pressed, point, InputLayer);
            }
            else if (e.ClickCount >= 2)
            {
                BeginTextEdit(AnnotationStyler.NewText(point, Toolbar), isNew: true, caretAt: null); // a double-click on the blank: a new text
            }
            else
            {
                ClearSelection(); // a single click on the blank only lets go of the selected text
            }

            e.Handled = true;
            return;
        }

        if (_tool is not AnnotationTool.None and not AnnotationTool.Select and not AnnotationTool.Eraser and not AnnotationTool.Cutout)
        {
            var candidate = HitDrawingAnnotation(point);
            if (candidate != null && SameFamily(candidate, _tool))
            {
                SelectAnnotation(candidate);
                _movingSelected = true;
                _lastPoint = point;
                _history.Arm(Editor.Items);
                CaptureMouse();
                e.Handled = true;
                return;
            }
        }

        if (_tool == AnnotationTool.Select || _tool == AnnotationTool.None)
        {
            var hit = HitAnnotation(point);
            if (hit != null)
            {
                SelectAnnotation(hit);
                _movingSelected = true;
                _history.Arm(Editor.Items);
                InputLayer.CaptureMouse();
                e.Handled = true;
                return;
            }

            ClearSelection();
            return;
        }

        BeginDrawingAt(point);
        InputLayer.CaptureMouse();
        e.Handled = true;
    }

    private void BeginDrawingAt(Point point)
    {
        if (_tool == AnnotationTool.Cutout)
        {
            // 抠除: the hole is an element of its own, there (and cut) while it is drawn.
            var cutout = new CutoutAnnotation { Thickness = EraserWidth };
            cutout.Points.Add(point);
            _history.Arm(Editor.Items);
            _history.CommitArmed();
            Editor.Items.Add(cutout);
            _eraserPath = cutout;
            _gesture = new CreationGesture(cutout, point);
            _erasing = true;
            UpdateUndoButtons();
            Editor.InvalidateVisual();
            return;
        }

        if (_tool == AnnotationTool.Eraser)
        {
            // The stroke erases live and is bound to the elements it touched on release.
            _eraserPath = new PenAnnotation { Thickness = EraserWidth };
            _eraserPath.Points.Add(point);
            _gesture = new CreationGesture(_eraserPath, point);
            _erasing = true;
            Editor.LiveEraser = _eraserPath.Points;
            Editor.LiveEraserWidth = _eraserPath.Thickness;
            Editor.LiveEraserStrength = Toolbar.EraserOpacity;
            Editor.LiveEraserSoftness = Toolbar.EraserSoftness;
            Editor.InvalidateVisual();
            return;
        }

        StartAnnotation(point);
    }

    private protected void Input_MouseMove(object sender, MouseEventArgs e)
    {
        var point = ToPixels(e.GetPosition(InputLayer));
        if (_eyedropper.Update(_tool, point, _gesture != null))
        {
            InputLayer.Cursor = Cursors.None; // the cross is the pointer
            return;
        }

        if (InputLayer.Cursor == Cursors.None && _gesture?.Target is not NumberAnnotation)
        {
            InputLayer.Cursor = ToolCursors.Get(_tool, _thickness, _color, CursorScale, _number);
        }

        if (UpdateTextPress(point))
        {
            return;
        }

        if (e.LeftButton == MouseButtonState.Released && _textEditor.FrameCursorAt(point) is { } frameCursor)
        {
            InputLayer.Cursor = frameCursor; // frame of the text being typed
            return;
        }

        if (_polyline != null)
        {
            _polyline.Move(point, IsShiftDown);
            Editor.InvalidateVisual();
            return;
        }

        if (_gesture != null)
        {
            _gesture.Pressure = PenEyedropper.Pressure(e, InputLayer); // tablet pen: the width follows the pressure
            _gesture.Move(point, IsShiftDown, IsCtrlDown, CreationGesture.AltHeld);
            if (_gesture.Target is NumberAnnotation && InputLayer.Cursor != Cursors.None)
            {
                InputLayer.Cursor = Cursors.None; // dragging out the arrow: its head is the pointer (a cursor would hide it)
            }

            Editor.InvalidateVisual();
            return;
        }

        if (_draggingWatermark != null)
        {
            if (!_dragMoved && (point - _pressPoint).Length * _zoom < 3)
            {
                return;
            }

            if (!_dragMoved)
            {
                _dragMoved = true;
                _history.CommitArmed();
                UpdateUndoButtons();
                InputLayer.Cursor = Cursors.SizeAll;
            }

            _draggingWatermark.Translate(point.X - _watermarkLast.X, point.Y - _watermarkLast.Y);
            _watermarkLast = point;
            Editor.InvalidateVisual();
            return;
        }

        if (TransformSelected(point))
        {
            return;
        }

        if (_movingSelected && _selected != null)
        {
            if (e.LeftButton != MouseButtonState.Pressed || !CanModifyElement(_selected)) return;
            var dx = point.X - _lastPoint.X;
            var dy = point.Y - _lastPoint.Y;
            if (Math.Abs(dx) > 0.01 || Math.Abs(dy) > 0.01)
            {
                if (!_dragMoved && (point - _pressPoint).Length * _zoom < 3)
                {
                    return;
                }

                if (!_dragMoved)
                {
                    CommitDuplicateDrag();
                    _moveOrigin = _selected.Bounds;
                    _movePress = point; // this frame's pointer: the move must not jump by an older press
                }

                _dragMoved = true;
                ClearAnnotationHover();
                _history.CommitArmed();
                UpdateUndoButtons();
                MoveSelectedTo(point);
                _lastPoint = point;
                Editor.InvalidateVisual();
            }

            return;
        }

        UpdateCursor(point);
        if (_tool == AnnotationTool.Watermark)
        {
            var watermark = AnnotationOps.FindWatermark(Editor.Items);
            var hover = watermark != null && watermark.HitTest(point, 2 / _zoom) ? watermark : null;
            InputLayer.Cursor = hover != null ? Cursors.Hand : Cursors.Arrow;
            if (!ReferenceEquals(Editor.HoverWatermark, hover))
            {
                Editor.HoverWatermark = hover;
                Editor.InvalidateVisual();
            }

            return;
        }

        UpdateAnnotationHover(point);
    }

    /// <summary>
    /// Right-click while the left button is still down undoes the gesture in progress
    /// (drawing, erasing, moving / resizing / rotating, dragging a text or the watermark).
    /// </summary>
    private protected virtual bool CancelGesture()
    {
        if (_textEditor.IsFraming)
        {
            _textEditor.CancelFrameDrag();
            return true;
        }

        if (_polyline != null)
        {
            DropPolyline();
            return true;
        }

        if (_active != null || _erasing)
        {
            Editor.Preview = null;
            Editor.LiveEraser = null;
            _active = null;
            _gesture = null;
            DropCutout();
            _erasing = false;
            _eraserPath = null;
            InputLayer.ReleaseMouseCapture();
            Editor.InvalidateVisual();
            return true;
        }

        if (_resizingAnnotation || _rotatingAnnotation || _movingSelected || _textPress != null || _draggingWatermark != null)
        {
            _duplicateSource = null;
            var target = _selected ?? _textPress;
            var index = target != null ? Editor.Items.IndexOf(target) : -1;
            var reverted = _history.CancelGesture(Editor.Items);
            _resizingAnnotation = false;
            _rotatingAnnotation = false;
            _movingSelected = false;
            _textPress = null;
            _draggingWatermark = null;
            _dragRotate = false;
            _dragScale = false;
            _pendingTextClick = false;
            _dragMoved = false;
            InputLayer.ReleaseMouseCapture();
            ReleaseMouseCapture();
            if (reverted)
            {
                ClearSelection();
                if (index >= 0 && index < Editor.Items.Count && Editor.Items[index] is not WatermarkAnnotation)
                {
                    SelectQuietly(Editor.Items[index]);
                }
            }

            UpdateUndoButtons();
            Editor.InvalidateVisual();
            return true;
        }

        return false;
    }

    private void Input_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_polyline != null)
        {
            FinishPolyline(); // right click ends the polyline
            _suppressContextMenu = true;
            e.Handled = true;
            return;
        }

        if (_active == null && !_erasing)
        {
            if (_tool is not AnnotationTool.None and not AnnotationTool.Select && e.LeftButton != MouseButtonState.Pressed)
            {
                // A right click with a tool in hand: put the tool down (选择, its settings row closes); the next
                // right click opens the menu.
                _textEditor.Commit();
                Toolbar.DeactivateTools();
                _suppressContextMenu = true;
                e.Handled = true;
            }

            return;
        }

        // Right click while drawing cancels the element being drawn.
        Editor.Preview = null;
        Editor.LiveEraser = null;
        _active = null;
        _gesture = null;
        DropCutout();
        _erasing = false;
        _eraserPath = null;
        _suppressContextMenu = true;
        InputLayer.ReleaseMouseCapture();
        Editor.InvalidateVisual();
        e.Handled = true;
    }

    private void Input_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var point = ToPixels(e.GetPosition(InputLayer));
        if (EndTextPress(point, selectAll: false))
        {
            return;
        }

        // A quick drag from the margin may reach the image only at button-up.
        if (IsEditor && _gesture is { } drawing && point != drawing.LastPointer)
            drawing.Move(point, IsShiftDown, IsCtrlDown, CreationGesture.AltHeld);

        InputLayer.ReleaseMouseCapture();
        _dragRotate = false;
        _dragScale = false;
        if (_polyline != null)
        {
            _polyline.Release(ToPixels(e.GetPosition(InputLayer)), IsShiftDown, 4 / _zoom);
            Editor.InvalidateVisual();
            return;
        }

        if (_draggingWatermark != null)
        {
            _draggingWatermark = null;
            _history.Disarm();
            _dragMoved = false;
            return;
        }

        if (_erasing)
        {
            _erasing = false;
            _gesture = null;
            Editor.LiveEraser = null;
            if (_eraserPath is CutoutAnnotation cutout)
            {
                // The hole goes into every element below it (it moves with them from now on).
                Cutouts.Bake(Editor.Items, cutout);
                UpdateUndoButtons(); // the hole was cut while drawing; its undo step exists
            }
            else if (_eraserPath != null)
            {
                // The state before the stroke becomes the undo step, but only if it erased something.
                var before = Editor.Items.Select(item => item.Clone()).ToList();
                if (AnnotationOps.BindEraser(Editor.Items, _eraserPath.Points, _eraserPath.Thickness, Toolbar.EraserOpacity, Toolbar.EraserSoftness))
                {
                    _history.Checkpoint(before);
                    UpdateUndoButtons();
                }
            }

            _eraserPath = null;
            Editor.InvalidateVisual();
            return;
        }

        if (_resizingAnnotation || _rotatingAnnotation)
        {
            _resizingAnnotation = false;
            _rotatingAnnotation = false;
            _history.Disarm();
            return;
        }

        if (_movingSelected)
        {
            _duplicateSource = null;
            _movingSelected = false;
            _history.Disarm();
            var clicked = _pendingTextClick && !_dragMoved;
            _pendingTextClick = false;
            _dragMoved = false;
            if (clicked && _selected is TextAnnotation selectedText)
            {
                BeginTextEdit(selectedText, isNew: false, caretAt: ToPixels(e.GetPosition(InputLayer)));
            }

            return;
        }

        if (_active != null)
        {
            CommitAnnotation();
        }
    }

    private void StartAnnotation(Point point)
    {
        ClearSelection();
        _active = AnnotationOps.Create(_tool, point, Toolbar, _number, MosaicSource);
        if (_active == null)
        {
            return;
        }

        if (_active is PolylineAnnotation polyline)
        {
            // Placed click by click, not in one drag.
            _active = null;
            _polyline = new PolylineDraft(polyline, point);
            Editor.Preview = polyline;
            Editor.InvalidateVisual();
            return;
        }

        _gesture = new CreationGesture(_active, point);
        _gesture.Apply();
        Editor.Preview = _active;
        Editor.InvalidateVisual();
    }

    /// <summary>折线 done (double-click, Enter, right click, another tool): it becomes an element.</summary>
    private protected void FinishPolyline()
    {
        if (_polyline is not { } draft)
        {
            return;
        }

        _polyline = null;
        InputLayer.ReleaseMouseCapture();
        _active = draft.Finish() ? draft.Target : null;
        CommitAnnotation();
    }

    private void DropPolyline()
    {
        _polyline = null;
        Editor.Preview = null;
        InputLayer.ReleaseMouseCapture();
        Editor.InvalidateVisual();
    }

    /// <summary>Keys while a polyline is being placed: Enter ends it, Esc drops it, Backspace takes a corner back.</summary>
    private bool PolylineKey(Key key)
    {
        if (_polyline == null)
        {
            return false;
        }

        if (key == Key.Enter)
        {
            FinishPolyline();
        }
        else if (key == Key.Escape || (key == Key.Back && !_polyline.RemoveLast()))
        {
            DropPolyline();
        }

        Editor.InvalidateVisual();
        return !AnnotationOps.IsModifier(key);
    }

    private void CommitAnnotation()
    {
        var annotation = _active;
        _active = null;
        _gesture = null;
        Editor.Preview = null;

        if (annotation == null || AnnotationOps.IsTooSmall(annotation))
        {
            Editor.InvalidateVisual();
            return;
        }

        if (annotation is NumberAnnotation)
        {
            _number++;
            InputLayer.Cursor = ToolCursors.Get(AnnotationTool.Number, _thickness, _color, CursorScale, _number); // the next number, at once
        }

        _history.Checkpoint(Editor.Items);
        Editor.Items.Add(annotation);
        UpdateUndoButtons();
        // The new element stays selected (wheel / Ctrl+wheel / frame adjust it right away);
        // freehand strokes don't — the next stroke usually follows immediately.
        if (annotation is not PenAnnotation and not MosaicBrushAnnotation)
        {
            SelectQuietly(annotation);
            _freshSelection = annotation;
        }
        else
        {
            Editor.InvalidateVisual();
        }
    }

    private void OnTextEditEnded(TextAnnotation text, bool removed)
    {
        if (_textEditor.Dirty && !(removed && _textEditor.IsNew))
        {
            _history.CommitArmed();
        }
        else
        {
            _history.Disarm();
        }

        UpdateUndoButtons();
        if (!removed && Editor.Items.Contains(text))
        {
            // Keep the finished text selected so its frame can be adjusted right away.
            SelectQuietly(text);
        }

        if (_editMode)
        {
            InputLayer.Focus();
        }
    }

    /// <summary>Selects an element without switching tools (the text tool keeps working).</summary>
    private protected void SelectQuietly(Annotation annotation)
    {
        _selected = annotation;
        Editor.Selected = annotation;
        if (annotation is not ImageAnnotation)
        {
            Toolbar.SyncFrom(annotation); // a picture has no colour or stroke to show
        }

        ClearAnnotationHover();
        Editor.InvalidateVisual();
    }

    private void BeginTextPress(TextAnnotation text, Point point, UIElement capture)
    {
        _textPress = text;
        _textPressPoint = point;
        _textPressMoved = false;
        _lastPoint = point;
        _textPressCapture = capture;
        _history.Arm(Editor.Items);
        capture.CaptureMouse();
    }

    /// <returns>True while a text press is in progress (the move is consumed).</returns>
    private bool UpdateTextPress(Point point)
    {
        if (_textPress == null)
        {
            return false;
        }

        if (!_textPressMoved && (point - _textPressPoint).Length * _zoom < 3)
        {
            return true;
        }

        if (!_textPressMoved)
        {
            _textPressMoved = true;
            _history.CommitArmed();
            UpdateUndoButtons();
            SelectQuietly(_textPress);
        }

        _textPress.Translate(point.X - _lastPoint.X, point.Y - _lastPoint.Y);
        _lastPoint = point;
        Editor.InvalidateVisual();
        return true;
    }

    private bool EndTextPress(Point point, bool selectAll)
    {
        if (_textPress is not { } pressed)
        {
            return false;
        }

        _textPress = null;
        _textPressCapture?.ReleaseMouseCapture();
        _textPressCapture = null;
        if (!_textPressMoved)
        {
            _history.Disarm();
            BeginTextEdit(pressed, isNew: false, caretAt: selectAll ? null : point, selectAll: selectAll);
        }

        return true;
    }

    private void BeginWatermarkEdit(WatermarkAnnotation watermark)
    {
        _editingWatermark = watermark;
        WatermarkEditor.Text = watermark.Text;
        WatermarkEditor.Visibility = Visibility.Visible;
        Canvas.SetLeft(WatermarkEditor, watermark.Rect.X * _zoom + 4);
        Canvas.SetTop(WatermarkEditor, watermark.Rect.Y * _zoom + 4);
        WatermarkEditor.Focus();
        Keyboard.Focus(WatermarkEditor);
        WatermarkEditor.SelectAll();
    }

    private void CommitWatermark()
    {
        if (_editingWatermark is not { } watermark)
        {
            return;
        }

        _editingWatermark = null;
        var text = WatermarkEditor.Text.Trim();
        WatermarkEditor.Visibility = Visibility.Collapsed;
        if (text.Length > 0 && text != watermark.Text)
        {
            _history.Checkpoint(Editor.Items);
            watermark.Text = text;
            UpdateUndoButtons();
            Editor.InvalidateVisual();
        }

        InputLayer.Focus();
    }

    private void WatermarkEditor_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            _editingWatermark = null;
            WatermarkEditor.Visibility = Visibility.Collapsed;
            InputLayer.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            CommitWatermark();
            e.Handled = true;
        }
    }

    private protected Annotation? HitAnnotation(Point point) =>
        AnnotationOps.HitTest(Editor.Items, point, 7 / _zoom, byContent: _tool is AnnotationTool.None or AnnotationTool.Select);

    private Annotation? HitDrawingAnnotation(Point point) =>
        AnnotationOps.HitDrawingAnnotation(Editor.Items, point, 7 / _zoom, _tool);

    /// <summary>上下层: the selected element moves within the stack (one undo step).</summary>
    private protected void MoveLayer(Annotation annotation, int to)
    {
        var items = Editor.Items;
        var from = items.IndexOf(annotation);
        to = Math.Clamp(to, 0, items.Count - 1);
        if (from < 0 || from == to)
        {
            return;
        }

        _history.Checkpoint(items);
        var moved = items[from];
        items.RemoveAt(from);
        items.Insert(to, moved);
        SelectQuietly(moved);
        UpdateUndoButtons();
        Editor.InvalidateVisual();
    }

    private protected void SelectAnnotation(Annotation annotation)
    {
        if (!CanModifyElement(annotation)) return;
        _selected = annotation;
        _tool = AnnotationTool.None;
        Toolbar.SetTool(AnnotationTool.None);
        Toolbar.SetSelection(annotation);
        if (annotation is ImageAnnotation)
        {
            // A picture has no colour or stroke: the tools keep theirs.
            InputLayer.IsHitTestVisible = false;
            InputLayer.Cursor = Cursors.Arrow;
            ImageHost.Cursor = Cursors.Arrow;
            ClearAnnotationHover();
            Editor.Selected = annotation;
            Editor.InvalidateVisual();
            return;
        }

        Toolbar.SetColor(annotation.Color);
        var size = annotation switch
        {
            TextAnnotation text => text.FontSize,
            WatermarkAnnotation watermark => watermark.FontSize,
            NumberAnnotation number => number.Radius,
            _ => annotation.Thickness
        };
        Toolbar.SetThickness(size);
        Toolbar.SetFill(annotation.Fill);
        Toolbar.SetCorner(annotation.CornerRadius);
        if (annotation is TextAnnotation selectedText)
        {
            Toolbar.SetStroke(selectedText.StrokeThickness > 0, selectedText.StrokeColor, selectedText.StrokeThickness);
        }

        _color = annotation.Color;
        _thickness = size;
        _fill = annotation.Fill;
        _corner = annotation.CornerRadius;
        InputLayer.IsHitTestVisible = false;
        InputLayer.Cursor = Cursors.Arrow;
        ImageHost.Cursor = Cursors.Arrow;
        ClearAnnotationHover();
        Editor.Selected = annotation;
        Editor.InvalidateVisual();
    }

    private bool TryBeginAnnotationTransform(Point point)
    {
        if (_selected == null || !CanModifyElement(_selected))
        {
            return false;
        }

        var hit = AnnotationEditor.HitFrame(_selected, point, 1 / _zoom);
        var bounds = _selected.Bounds;
        var center = new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        _resizingAnnotation = false;
        _rotatingAnnotation = false;
        _annotationCenter = center;
        _annotationStartBounds = bounds;
        _lastPoint = point;
        _transformPress = point;
        _transformStarted = false;

        if (hit.IsHandle)
        {
            _resizingAnnotation = true;
            _resizeFlip = (false, false);
            _annotationHandle = hit.Handle;
            _resizeGrab = AnnotationOps.ResizeGrab(bounds, _selected.Rotation, hit.Handle, point);
            return true;
        }

        if (hit.Rotate)
        {
            _rotatingAnnotation = true;
            _annotationStartRotation = _selected.Rotation;
            _annotationRotateStartAngle = Math.Atan2(point.Y - center.Y, point.X - center.X) * 180 / Math.PI;
            return true;
        }

        if (hit.Inside && AnnotationOps.InsideMoves(_selected, _tool, point, 7 / _zoom))
        {
            _movingSelected = true;
            return true;
        }

        return false;
    }

    private protected void ClearSelection()
    {
        _duplicateSource = null;
        _freshSelection = null;
        _selected = null;
        Editor.Selected = null;
        _resizingAnnotation = false;
        _rotatingAnnotation = false;
        if (Toolbar != null)
        {
            Toolbar.SetSelection(null);
        }

        ImageHost.Cursor = Cursors.Arrow;
        ClearAnnotationHover();
        Editor.InvalidateVisual();
    }

    private protected void UpdateCursor(Point point)
    {
        if (_tool is AnnotationTool.Select or AnnotationTool.None)
        {
            InputLayer.Cursor = HitAnnotation(point) != null ? Cursors.SizeAll : Cursors.Arrow;
        }
        else
        {
            InputLayer.Cursor = ToolCursors.Get(_tool, _thickness, _color, CursorScale, _number);
        }
    }

    private void UpdateAnnotationHover(Point point)
    {
        if (_tool is AnnotationTool.None or AnnotationTool.Select or AnnotationTool.Eraser or AnnotationTool.Cutout)
        {
            ClearAnnotationHover();
            return;
        }

        // Use the same frame hit for the cursor and the press, including the move band of selected text.
        if (_selected != null && AnnotationOps.SelectionHit(_selected, IsFreshSelection, _tool, point, 1 / _zoom) is { } frame &&
            (frame.IsHandle || frame.Rotate || (frame.Inside && _selected is TextAnnotation && _tool == AnnotationTool.Text)))
        {
            ClearAnnotationHover();
            InputLayer.Cursor = frame.IsHandle ? AnnotationEditor.ResizeCursor(frame.Handle, _selected.Rotation)
                : frame.Rotate ? ToolCursors.GetRotationCursor(true) : Cursors.SizeAll;
            return;
        }

        var hit = HitDrawingAnnotation(point);
        if (hit != null && SameFamily(hit, _tool))
        {
            var bounds = hit.Bounds;
            bounds.Inflate(4 / (1.0 / _zoom), 4 / (1.0 / _zoom));
            Editor.HoverBounds = bounds;
            Editor.HoverElement = hit; // drawn as its selection frame will be
            Editor.HoverLabel = _tool == AnnotationTool.Text ? "单击编辑 · 拖动移动" : "点击选中并继续编辑";
            Editor.ShowHover = true;
            InputLayer.Cursor = _tool switch
            {
                AnnotationTool.Text => Cursors.IBeam,
                AnnotationTool.Number => ToolCursors.Get(AnnotationTool.Number, _thickness, _color, CursorScale, _number),
                _ => Cursors.Hand
            };
            Editor.InvalidateVisual();
            return;
        }

        ClearAnnotationHover();
        InputLayer.Cursor = ToolCursors.Get(_tool, _thickness, _color, CursorScale, _number);
    }

    private void ClearAnnotationHover()
    {
        if (!Editor.ShowHover && Editor.HoverBounds == Rect.Empty)
        {
            return;
        }

        Editor.ShowHover = false;
        Editor.HoverBounds = Rect.Empty;
        Editor.HoverElement = null;
        Editor.HoverLabel = null;
        Editor.InvalidateVisual();
    }

    private static bool SameFamily(Annotation annotation, AnnotationTool tool) => tool switch
    {
        AnnotationTool.Rectangle or AnnotationTool.Ellipse =>
            annotation is RectAnnotation or EllipseAnnotation,
        AnnotationTool.Line or AnnotationTool.Arrow =>
            annotation is LineAnnotation or ArrowAnnotation,
        AnnotationTool.Polyline => annotation is PolylineAnnotation,
        AnnotationTool.Pen or AnnotationTool.Highlighter => false,
        AnnotationTool.Mosaic or AnnotationTool.Watermark =>
            annotation is MosaicAnnotation or WatermarkAnnotation,
        AnnotationTool.Text => annotation is TextAnnotation,
        AnnotationTool.Number => annotation is NumberAnnotation,
        AnnotationTool.Spotlight => annotation is SpotlightAnnotation,
        _ => false
    };

    private bool UpdateAnnotationTransformCursor(Point point)
    {
        if (_selected == null)
        {
            return false;
        }

        var hit = AnnotationOps.SelectionHit(_selected, IsFreshSelection, _tool, point, 1 / _zoom);
        if (hit.IsHandle)
        {
            ImageHost.Cursor = AnnotationEditor.ResizeCursor(hit.Handle, _selected.Rotation);
            return true;
        }

        if (hit.Rotate)
        {
            ImageHost.Cursor = ToolCursors.GetRotationCursor(true);
            return true;
        }

        if (hit.Inside && _tool is AnnotationTool.None or AnnotationTool.Select)
        {
            ImageHost.Cursor = Cursors.SizeAll;
            return true;
        }

        return false;
    }

    private void AdjustActiveToolByWheel(int delta)
    {
        var step = Math.Sign(delta) * (_tool is AnnotationTool.Text or AnnotationTool.Number ? 2 : 1);
        var value = _tool switch
        {
            AnnotationTool.Text => Math.Clamp(_thickness + step, 8, 64),
            AnnotationTool.Number => Math.Clamp(_thickness + step, 8, 40),
            AnnotationTool.MosaicBrush => Math.Clamp(_thickness + step * 2, 4, 80),
            AnnotationTool.Watermark => Math.Clamp(_thickness + step * 2, 10, 120),
            AnnotationTool.Eraser or AnnotationTool.Cutout => Math.Clamp(_thickness + step * 2, 4, 80),
            AnnotationTool.Pen or AnnotationTool.Highlighter => Math.Clamp(Math.Round(_thickness) + step, 1, 100),
            _ => Math.Clamp(Math.Round(_thickness) + step, 1, 16) // one notch = one size (it was 0.5: 2–3 notches per visible step)
        };

        _thickness = value;
        Toolbar.SetThickness(value);
        InputLayer.Cursor = ToolCursors.Get(_tool, _thickness, _color, CursorScale, _number);
    }

    private void AdjustSelectedByWheel(int delta, bool opacity)
    {
        if (_selected == null)
        {
            return;
        }

        var highlighterOpacity = opacity && PenAnnotation.IsHighlighter(_selected);
        _history.CheckpointCoalesced(Editor.Items, highlighterOpacity ? (object)"highlighter-opacity" : (opacity ? "opacity" : "wheel", _selected));
        UpdateUndoButtons();
        if (opacity)
        {
            if (_selected is WatermarkAnnotation)
            {
                _selected.Opacity = Math.Clamp(Math.Round(_selected.Opacity + Math.Sign(delta) * 0.05, 2), 0.05, 1);
                Toolbar.SyncFrom(_selected);
            }
            else if (highlighterOpacity)
            {
                var target = AnnotationOps.WheelOpacity(_selected.HighlighterOpacity, delta);
                foreach (var stroke in Editor.Items.Where(PenAnnotation.IsHighlighter))
                {
                    stroke.HighlighterOpacity = target;
                }

                Toolbar.SetOpacity(target);
            }
            else
            {
                _selected.Opacity = AnnotationOps.WheelOpacity(_selected.Opacity, delta);
                Toolbar.SetOpacity(_selected.Opacity);
            }
        }
        else if (AnnotationOps.WheelSize(_selected, delta, MosaicSource) is { } size)
        {
            _thickness = size;
            Toolbar.SetThickness(size);
        }
        else if (_selected is not ImageAnnotation)
        {
            Toolbar.SyncFrom(_selected);
        }

        Editor.InvalidateVisual();
    }

    /// <summary>
    /// The pin's text is out of the way: text selection is off in the settings, or the 拖动贴图 key is held (a modifier,
    /// a combination of them, or any other key set in the settings).
    /// </summary>
    private static bool IsTextBypassHeld()
    {
        if (!App.Config.PinTextSelect)
        {
            return true;
        }

        var setting = App.Config.TextBypassModifier;
        if (string.IsNullOrWhiteSpace(setting))
        {
            setting = "Alt";
        }

        var modifiers = Keyboard.Modifiers;
        var held = false;
        foreach (var part in setting.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var down = part.ToUpperInvariant() switch
            {
                "ALT" => (modifiers & ModifierKeys.Alt) != 0,
                "CTRL" or "CONTROL" => (modifiers & ModifierKeys.Control) != 0,
                "SHIFT" => (modifiers & ModifierKeys.Shift) != 0,
                "SPACE" => Keyboard.IsKeyDown(Key.Space),
                _ => Enum.TryParse<Key>(part, true, out var key) && Keyboard.IsKeyDown(key)
            };
            if (!down)
            {
                return false; // every part of a combination
            }

            held = true;
        }

        return held;
    }

    /// <summary>Removes every annotation from the pin (undoable while editing).</summary>
    /// <summary>清空批注: everything drawn goes; pictures on the editor's canvas are no annotations and stay.</summary>
    private void ClearAnnotations()
    {
        if (!Editor.Items.Any(item => item is not ImageAnnotation))
        {
            return;
        }

        _textEditor.Commit();
        if (_editMode)
        {
            _history.Checkpoint(Editor.Items);
        }

        Editor.Items.RemoveAll(item => item is not ImageAnnotation);
        _number = 1; // 序号 start from 1 again
        if (_tool == AnnotationTool.Number)
        {
            InputLayer.Cursor = ToolCursors.Get(_tool, _thickness, _color, CursorScale, _number);
        }

        ClearSelection();
        UpdateUndoButtons();
        Editor.InvalidateVisual();
        if (!_editMode)
        {
            SourceImage = _baseImage;
            Img.Source = _baseImage;
            RefreshTextLayer();
        }
    }

    /// <summary>
    /// After a click on the toolbar (its own, never-activated window) the keys — Tab, Esc,
    /// tool letters — must reach the pin: make sure it is the active window and the canvas has
    /// the keyboard focus (unless a text is being typed).
    /// </summary>
    private protected void ReclaimKeyboard()
    {
        if (!_editMode || _textEditor.IsActive || _editingWatermark != null || Toolbar.IsMenuOpen)
        {
            return;
        }

        if (!IsActive)
        {
            Activate();
        }

        // The drawing layer takes the keyboard; if it cannot (hidden), the window does: keys must
        // never stay with a size box the user has left.
        if (!InputLayer.Focus())
        {
            Keyboard.Focus(this);
        }
    }

    /// <summary>A cut-out being drawn is cancelled (right click / Esc): the hole goes again.</summary>
    private void DropCutout()
    {
        if (_erasing && _eraserPath is CutoutAnnotation)
        {
            _history.CancelGesture(Editor.Items);
            UpdateUndoButtons();
        }
    }
}
