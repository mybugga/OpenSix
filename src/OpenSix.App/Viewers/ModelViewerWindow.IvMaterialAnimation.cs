using System.Numerics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using OpenSix.Core.Formats.GtaIv;

namespace OpenSix.App.Viewers;

public partial class ModelViewerWindow
{
    sealed class WadMaterialPlayback(IReadOnlyList<WadUvAnimation> animations)
    {
        readonly List<Binding> bindings = [];

        public bool Attach(MeshGeometry3D mesh, int shaderIndex, Vector2[] coordinates)
        {
            if (animations.FirstOrDefault(animation => animation.ShaderIndex == shaderIndex) is not { } animation)
                return false;
            bindings.Add(new Binding(mesh, animation, coordinates));
            return true;
        }

        public void Clear() => bindings.Clear();

        public void Apply(double elapsed)
        {
            foreach (var binding in bindings)
                binding.Apply(elapsed);
        }

        sealed class Binding(MeshGeometry3D mesh, WadUvAnimation animation, Vector2[] coordinates)
        {
            Matrix3x2 previous = Matrix3x2.Identity;

            public void Apply(double elapsed)
            {
                var transform = animation.Sample(elapsed);
                if (transform == previous)
                    return;
                var points = new PointCollection(coordinates.Length);
                foreach (var coordinate in coordinates)
                {
                    var transformed = Vector2.Transform(coordinate, transform);
                    points.Add(new Point(transformed.X, transformed.Y));
                }
                mesh.TextureCoordinates = points;
                previous = transform;
            }
        }
    }
}
