// (c) Copyright Microsoft Corporation.
// This source is subject to the Microsoft Public License (Ms-PL).
// Please see http://go.microsoft.com/fwlink/?LinkID=131993 for details.
// All other rights reserved.

using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Media3D;

namespace Microsoft.Phone.Controls
{

    internal sealed class ShaderProjectionRenderer
    {
        internal const double MaxOutputExtent = 4096.0;

        private readonly UIElement _element;
        private PerspectiveShaderEffect? _effect;
        private Projection? _projection;
        private Effect? _previousEffect;
        private bool _hasPreviousEffect;
        private Effect? _blockedEffect;
        private bool _attached;
        private bool _released;
        private bool _restoreHitTestVisible;
        private bool _savedHitTestVisible;

        private Size _frameSize;
        private Rect _frameOutput;
        private Rect _frameContent;
        private HomographyMatrix _frameInverse;
        private bool _frameEnabled;
        private bool _hasFrame;


        private void OnProjectionChanged(object? sender, EventArgs e) => Invalidate();
        private void OnSizeChanged(object sender, SizeChangedEventArgs e) => Invalidate();
        private void OnLayoutUpdated(object? sender, EventArgs e) => Invalidate();
        public ShaderProjectionRenderer(UIElement element)
        {
            _element = element ?? throw new ArgumentNullException(nameof(element));

            if (element is FrameworkElement frameworkElement)
            {
                frameworkElement.SizeChanged += OnSizeChanged;
            }
            else
            {
                element.LayoutUpdated += OnLayoutUpdated;
            }

            _projection = element.Projection;
            _projection?.ProjectionChanged += OnProjectionChanged;
        }


        /// <summary>
        /// Recomputes the homography, the output bounds and the shader
        /// constants, and detaches the effect when nothing is projected.
        /// </summary>
        public void Invalidate()
        {
            if (_released)
            {
                return;
            }

            Size size = _element.RenderSize;
            if (_element is FrameworkElement element)
            {
                var width = Math.Max(0, element.ActualWidth + element.Margin.Left + element.Margin.Right);
                var height = Math.Max(0, element.ActualHeight + element.Margin.Top + element.Margin.Bottom);
                size = new Size(width, height);
            }
            Projection? projection = _element.Projection;

            if (projection == null || size.Width <= 0 || size.Height <= 0)
            {
                Detach();
                return;
            }

            if (projection.IsIdentity && !_element.PreferShader)
            {
                Detach();
                return;
            }

            Matrix3D matrix = projection.ToMatrix3D(size);
            Rect content = GetContentBounds(_element, size);
            Rect layout = new Rect(size);

            // The camera culls everything that is not in front of it. Testing
            // the plane center keeps a plane that straddles the camera from
            // rendering the mirrored ghost the homography alone would produce.
            if (ProjectionMath.GetPlaneDistance(matrix, _element.PerspectiveDepth) <= 0)
            {
                ApplyFrame(size, HomographyMatrix.Identity, HomographyMatrix.Identity, content, content, default, false);
                return;
            }

            var forward = ProjectionMath.CreateHomography(matrix, size, _element.PerspectiveDepth);
            if (!forward.TryInvert(out HomographyMatrix inverse))
            {
                ApplyFrame(size, HomographyMatrix.Identity, HomographyMatrix.Identity, content, content, default, false);
                return;
            }

            Rect projected = forward.TransformBounds(layout);
            Rect surface = ComputeSurface(layout, content, projected);
            var padding = new Thickness(
                Math.Max(0, content.Left - surface.Left),
                Math.Max(0, content.Top - surface.Top),
                Math.Max(0, surface.Right - content.Right),
                Math.Max(0, surface.Bottom - content.Bottom));
            ApplyFrame(size, inverse, forward, surface, content, padding, true);
        }

        /// <summary>
        /// Restores the element's previous effect and stops listening to the
        /// projection.
        /// </summary>
        public void Release()
        {
            if (_released)
            {
                return;
            }

            _released = true;

            if (_element is FrameworkElement frameworkElement)
            {
                frameworkElement.SizeChanged -= OnSizeChanged;
            }
            else
            {
                _element.LayoutUpdated -= OnLayoutUpdated;
            }

            _projection?.ProjectionChanged -= OnProjectionChanged;
            _projection = null;

            Detach();
        }

        private void ApplyFrame(Size size, HomographyMatrix inverse, HomographyMatrix forward, Rect surface, Rect content, Thickness padding, bool enabled = false)
        {
            if (_hasFrame && _frameEnabled == enabled && _frameSize == size && _frameOutput == surface && _frameContent == content && _frameInverse.Equals(inverse))
            {
                return;
            }

            if (!EnsureAttached())
            {
                return;
            }

            _effect?.Update(inverse, forward, surface, padding, size, enabled);

            _frameSize = size;
            _frameOutput = surface;
            _frameContent = content;
            _frameInverse = inverse;
            _frameEnabled = enabled;
            _hasFrame = true;
        }

        private bool EnsureAttached()
        {
            if (_attached)
            {
                if (ReferenceEquals(_element.Effect, _effect))
                {
                    return true;
                }

                _attached = false;
                _hasPreviousEffect = false;
                _previousEffect = null;
            }

            _effect ??= new PerspectiveShaderEffect();

            Effect current = _element.Effect;
            if (current != null && !ReferenceEquals(current, _effect))
            {
                if (ReferenceEquals(_blockedEffect, current))
                {
                    return false;
                }

                if (_element.EffectConflictBehavior != EffectConflictBehavior.Replace)
                {
                    _blockedEffect = current;
                    return false;
                }

                _blockedEffect = null;
                _previousEffect = current;
                _hasPreviousEffect = true;
            }

            _element.Effect = _effect;
            _attached = true;
            ApplyHitTestPolicy(true);
            return true;
        }

        private void Detach()
        {
            _hasFrame = false;

            // Restoring input must not depend on the effect still being ours:
            // the element must never keep IsHitTestVisible = false because the
            // shader was replaced while it was attached.
            ApplyHitTestPolicy(false);

            if (!_attached)
            {
                return;
            }

            _attached = false;

            if (ReferenceEquals(_element.Effect, _effect))
            {
                _element.Effect = _hasPreviousEffect ? _previousEffect : null;
            }

            _hasPreviousEffect = false;
            _previousEffect = null;
        }

        private void ApplyHitTestPolicy(bool attached)
        {

            if (attached && _element.HitTestPolicy == HitTestPolicy.Disabled)
            {
                if (!_restoreHitTestVisible)
                {
                    _savedHitTestVisible = _element.IsHitTestVisible;
                    _restoreHitTestVisible = true;
                }

                _element.IsHitTestVisible = false;
                return;
            }

            if (_restoreHitTestVisible)
            {
                _restoreHitTestVisible = false;
                _element.IsHitTestVisible = _savedHitTestVisible;
            }
        }


        /// <summary>
        /// Returns the bounds of the element's rendered content in its own
        /// coordinate space. WPF sizes an effect surface from these bounds
        /// (expanded by the effect's padding), not from the layout size: a
        /// TextBlock without a background, for example, only paints its glyph
        /// ink bounds.
        /// </summary>
        private static Rect GetContentBounds(UIElement element, Size size)
        {
            Rect bounds;
            try
            {
                bounds = VisualTreeHelper.GetDescendantBounds(element);
            }
            catch
            {
                bounds = Rect.Empty;
            }

            if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0 ||
                !double.IsFinite(bounds.X) || !double.IsFinite(bounds.Y) ||
                !double.IsFinite(bounds.Width) || !double.IsFinite(bounds.Height))
            {
                return new Rect(size);
            }

            return bounds;
        }

        /// <summary>
        /// Computes the surface covered by the effect. The shader treats the
        /// surface as a rectangle in the element's local coordinate space that
        /// maps the full layout bounds, so the surface must contain both the
        /// layout bounds and the rendered content bounds and be expanded to
        /// include the projected bounds. Padding is then derived from the
        /// content bounds, because that is what WPF anchors the effect cell to.
        /// </summary>
        private static Rect ComputeSurface(Rect layout, Rect content, Rect projected)
        {
            Rect baseRect = Rect.Union(layout, content);
            double maxWidth = Math.Max(MaxOutputExtent, baseRect.Width);
            double maxHeight = Math.Max(MaxOutputExtent, baseRect.Height);

            if (projected.IsEmpty)
            {
                // A corner maps to infinity: bound the surface symmetrically.
                double padX = Math.Max(0, (maxWidth - baseRect.Width) / 2.0);
                double padY = Math.Max(0, (maxHeight - baseRect.Height) / 2.0);
                return new Rect(baseRect.X - padX, baseRect.Y - padY, baseRect.Width + (2 * padX), baseRect.Height + (2 * padY));
            }

            double left = Math.Min(baseRect.Left, projected.Left);
            double top = Math.Min(baseRect.Top, projected.Top);
            double right = Math.Max(baseRect.Right, projected.Right);
            double bottom = Math.Max(baseRect.Bottom, projected.Bottom);

            left = Math.Max(left, baseRect.Right - maxWidth);
            top = Math.Max(top, baseRect.Bottom - maxHeight);
            right = Math.Min(right, baseRect.Left + maxWidth);
            bottom = Math.Min(bottom, baseRect.Top + maxHeight);

            if (right <= baseRect.Left || bottom <= baseRect.Top)
            {
                return baseRect;
            }

            return new Rect(left, top, right - left, bottom - top);
        }
    }
}
