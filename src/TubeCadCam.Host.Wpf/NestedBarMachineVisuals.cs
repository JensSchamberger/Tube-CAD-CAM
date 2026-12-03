using System.Windows.Media;
using System.Windows.Media.Media3D;
using TubeCadCam.Geometry;

namespace TubeCadCam.Host.Wpf;

public partial class NestedBarWindow
{
    private static readonly Material MachineHousing = CreateMaterial(Color.FromRgb(44, 64, 84));
    private static readonly Material Steel = CreateMetal(Color.FromRgb(151, 177, 198));
    private static readonly Material DarkMetal = CreateMetal(Color.FromRgb(61, 76, 91));
    private static readonly Material Copper = CreateMetal(Color.FromRgb(218, 129, 69));
    private static readonly Material Accent = CreateMotionMaterial(Color.FromRgb(67, 210, 224));

    private static Model3DGroup CreateLaserHead(double gap, double radius)
    {
        var head = new Model3DGroup();
        head.Children.Add(CreateMotionModel(CreateAxialMesh(
            [(gap, 0.18 * radius), (gap + 0.14 * radius, 0.18 * radius),
             (gap + 0.65 * radius, 0.48 * radius), (gap + 0.92 * radius, 0.48 * radius)]), Copper));
        head.Children.Add(CreateMotionModel(CreateAxialMesh(
            [(gap + 0.92 * radius, 0.49 * radius), (gap + 1.08 * radius, 0.66 * radius),
             (gap + 1.9 * radius, 0.66 * radius)]), Steel));
        head.Children.Add(CreateMotionModel(CreateAxialMesh(
            [(gap + 1.63 * radius, 0.76 * radius), (gap + 1.93 * radius, 0.76 * radius)]), DarkMetal));
        head.Children.Add(Box(new(0, 0, gap + 2.72 * radius),
            1.65 * radius, 1.42 * radius, 1.83 * radius, Steel));
        head.Children.Add(Box(new(0, -0.70 * radius, gap + 2.72 * radius),
            1.42 * radius, 0.24 * radius, 1.33 * radius, MachineHousing));
        head.Children.Add(Box(new(0, 0, gap + 3.67 * radius),
            1.75 * radius, 1.50 * radius, 0.22 * radius, DarkMetal));
        foreach (double x in new[] { -0.39 * radius, 0.39 * radius })
        {
            var port = CreateMotionModel(CreateAxialMesh([(0, 0.18 * radius), (0.25 * radius, 0.18 * radius)]), Accent);
            port.Transform = new MatrixTransform3D(new Matrix3D(
                1, 0, 0, 0, 0, 0, 1, 0, 0, -1, 0, 0, x, -0.81 * radius, gap + 2.9 * radius, 1));
            head.Children.Add(port);
        }
        return head;
    }

    private static Model3DGroup CreateRotaryFixture(TriangleMesh stock)
    {
        Bounds3 bounds = stock.Bounds;
        Vector3 center = bounds.Center;
        double bore = stock.Positions.Max(point => new Vector2(point.Y - center.Y, point.Z - center.Z).Length);
        double scale = Math.Max(bore, 18);
        double end = bounds.Max.X;
        double jawCenterX = end - Math.Min(scale * 0.22, (end - bounds.Min.X) / 4);
        double faceX = jawCenterX + scale * 0.25;
        double ringOuter = bore + scale * 0.8;
        var fixture = new Model3DGroup();

        AddRing(faceX, 0.46 * scale, bore + 0.16 * scale, ringOuter, Steel);
        AddRing(faceX + 0.46 * scale, 0.56 * scale, bore + 0.16 * scale, ringOuter * 0.93, DarkMetal);
        double top = center.Z - ringOuter * 0.72;
        double bottom = center.Z - ringOuter * 1.65;
        fixture.Children.Add(Box(center with { X = faceX + 0.8 * scale, Z = (top + bottom) / 2 },
            1.15 * scale, ringOuter * 1.15, top - bottom, MachineHousing));
        fixture.Children.Add(Box(center with { X = faceX + 0.75 * scale, Z = bottom - 0.14 * scale },
            2.1 * scale, 2.2 * ringOuter, 0.28 * scale, DarkMetal));

        for (int i = 0; i < 3; i++)
        {
            double angle = (90 + 120 * i) * Math.PI / 180;
            Vector2 radial = new(Math.Cos(angle), Math.Sin(angle));
            Vector2 tangent = new(-radial.Y, radial.X);
            double contact = stock.Positions.Max(point => new Vector2(point.Y - center.Y, point.Z - center.Z).Dot(radial));
            double outer = ringOuter - 0.08 * scale;
            var section = Polygon2.Rectangle(outer - contact, 0.36 * scale, new Vector2((outer + contact) / 2, 0));
            TriangleMesh jaw = PrismBuilder.Build(section,
                (point, x) => new Vector3(x, center.Y + radial.X * point.X + tangent.X * point.Y,
                    center.Z + radial.Y * point.X + tangent.Y * point.Y),
                jawCenterX - 0.23 * scale, faceX + 0.10 * scale);
            fixture.Children.Add(CreateMotionModel(MeshConverter.ToGeometry(jaw), DarkMetal));
        }
        return fixture;

        void AddRing(double x, double length, double inner, double outer, Material material)
        {
            var ring = CreateMotionModel(CreateChuckRing(inner, outer, length), material);
            ring.Transform = new MatrixTransform3D(new Matrix3D(
                0, 1, 0, 0, 0, 0, 1, 0, 1, 0, 0, 0, x, center.Y, center.Z, 1));
            fixture.Children.Add(ring);
        }
    }

    private static GeometryModel3D Box(Vector3 center, double length, double width, double height, Material material)
    {
        TriangleMesh mesh = PrismBuilder.Build(Polygon2.Rectangle(width, height, new Vector2(center.Y, center.Z)),
            (point, x) => new Vector3(x, point.X, point.Y), center.X - length / 2, center.X + length / 2);
        return CreateMotionModel(MeshConverter.ToGeometry(mesh), material);
    }

    private static MeshGeometry3D CreateChuckRing(double inner, double outer, double length)
    {
        const int count = 48;
        var mesh = new MeshGeometry3D();
        foreach ((double radius, double height) in new[] { (outer, 0d), (outer, length), (inner, length), (inner, 0d) })
        {
            for (int side = 0; side < count; side++)
            {
                double angle = 2 * Math.PI * side / count;
                mesh.Positions.Add(new Point3D(radius * Math.Cos(angle), radius * Math.Sin(angle), height));
            }
        }
        for (int ring = 0; ring < 4; ring++)
        {
            int nextRing = (ring + 1) % 4;
            for (int side = 0; side < count; side++)
            {
                int nextSide = (side + 1) % count;
                int a = ring * count + side, b = ring * count + nextSide;
                int c = nextRing * count + nextSide, d = nextRing * count + side;
                foreach (int index in new[] { a, b, c, a, c, d })
                    mesh.TriangleIndices.Add(index);
            }
        }
        return mesh;
    }

    private static Material CreateMetal(Color color)
    {
        var material = new MaterialGroup
        {
            Children = { new DiffuseMaterial(new SolidColorBrush(color)), new SpecularMaterial(Brushes.White, 36) },
        };
        material.Freeze();
        return material;
    }
}
