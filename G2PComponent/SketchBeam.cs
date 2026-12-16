using System.Drawing;
using System.Globalization;
using System.Text.RegularExpressions;

using D2P_Core;
using D2P_Core.Interfaces;
using D2P_Core.Utility;
using GluLamb;
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.Input.Custom;

namespace G2PComponents
{
    /// <summary>
    /// Where the section's Y-axis goes on a planar curve: in the curve's plane
    /// (PlanarOrientation), or along the plane's normal. Keep: as the beam's label has it.
    /// </summary>
    public enum PlanarMode { InPlane, Normal, Keep }

    /// <summary>
    /// Beams sketched from centrelines (MakeBeam, ChangeBeamSection). A beam is a component of
    /// type B{w}x{h} ("B45x95 - Beam 45x95") with the centreline on Axis and the body on
    /// Geometry. The label plane holds the orientation: X along the axis at its start, Y along
    /// the section's height. Width is across Y.
    /// </summary>
    public static class SketchBeam
    {
        public static readonly Color LayerColor = Color.Peru;
        public const double LabelSize = 5.0;

        /// <summary>
        /// Sections offered as options. Sections already in the document are offered too.
        /// </summary>
        public static readonly string[] Presets =
        {
            "45x95", "45x145", "45x195", "45x245", "70x200", "90x90", "115x315", "140x360", "190x450"
        };

        public static string LastSection = "45x95";
        public static PlanarMode LastPlanarMode = PlanarMode.InPlane;

        private static readonly Regex SectionPattern = new Regex(@"^\s*B?\s*(\d+(?:[.,]\d+)?)\s*[xX*]\s*(\d+(?:[.,]\d+)?)\s*$");
        private static readonly Regex TypePattern = new Regex(@"^B\d+x\d+$");

        private const string CounterSection = "G2PComponents";
        private const string CounterEntry = "BeamCounter";
        private const string IdPrefix = "B-";

        public static bool IsBeamType(string typeId) => typeId != null && TypePattern.IsMatch(typeId);

        /// <summary>
        /// Parse "45x95", "B45x95" or "45 x 95". Sizes are rounded to whole units.
        /// </summary>
        public static bool TryParseSection(string text, out int width, out int height)
        {
            width = height = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;

            var m = SectionPattern.Match(text);
            if (!m.Success) return false;

            double w = double.Parse(m.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
            double h = double.Parse(m.Groups[2].Value.Replace(',', '.'), CultureInfo.InvariantCulture);

            width = (int)Math.Round(w);
            height = (int)Math.Round(h);
            if (width != w || height != h)
                RhinoApp.WriteLine($"Section rounded to {width}x{height}.");

            return width > 0 && height > 0;
        }

        public static ComponentType BeamType(int width, int height) =>
            new ComponentType($"B{width}x{height}", $"Beam {width}x{height}", Context.settings, LabelSize, LayerColor);

        /// <summary>
        /// Ask for a section: type it in or pick a preset. Enter keeps the default.
        /// The PlanarCurves option sets the orientation on planar curves, one of the given modes.
        /// </summary>
        public static bool GetSection(RhinoDoc doc, string defaultSection, PlanarMode[] modes, ref PlanarMode mode, out int width, out int height)
        {
            width = height = 0;

            var options = new List<string>(Presets);
            foreach (var layer in Layers.FindAllExistentComponentTypeRootLayers(Context.settings, doc))
            {
                var typeId = Layers.GetComponentTypeID(layer, Context.settings);
                if (IsBeamType(typeId) && !options.Contains(typeId.Substring(1)))
                    options.Add(typeId.Substring(1));
            }

            string text;
            while (true)
            {
                var gs = new GetString();
                gs.SetCommandPrompt("Section (width x height)");
                gs.SetDefaultString(defaultSection);
                gs.AcceptNothing(true);
                int modeOption = gs.AddOptionList("PlanarCurves", modes.Select(m => m.ToString()), Array.IndexOf(modes, mode));
                foreach (var option in options)
                    gs.AddOption($"B{option}");

                var res = gs.Get();
                if (gs.CommandResult() != Rhino.Commands.Result.Success)
                    return false;

                if (res == Rhino.Input.GetResult.Option && gs.OptionIndex() == modeOption)
                {
                    mode = modes[gs.Option().CurrentListOptionIndex];
                    continue;
                }

                text = res == Rhino.Input.GetResult.Option ? gs.Option().EnglishName
                    : res == Rhino.Input.GetResult.Nothing ? defaultSection
                    : gs.StringResult();
                break;
            }

            if (!TryParseSection(text, out width, out height))
            {
                RhinoApp.WriteLine($"'{text}' isn't a section: type it as 45x95.");
                return false;
            }

            LastSection = $"{width}x{height}";
            return true;
        }

        /// <summary>
        /// Next free beam ID from the document's beam counter.
        /// </summary>
        public static string NextId(RhinoDoc doc)
        {
            int.TryParse(doc.Strings.GetValue(CounterSection, CounterEntry), out int counter);

            // Skip IDs already in use (e.g. a file from before the counter, or pasted beams)
            var used = new HashSet<string>(doc.Objects
                .GetObjectList(ObjectType.Annotation)
                .Select(o => (o.Geometry as TextEntity)?.PlainText)
                .Where(x => x != null && x.StartsWith(IdPrefix))!);

            string id;
            do
            {
                counter++;
                id = $"{IdPrefix}{counter:000}";
            } while (used.Contains(id));

            doc.Strings.SetString(CounterSection, CounterEntry, counter.ToString());
            return id;
        }

        /// <summary>
        /// Orientation of a new beam, relative to a construction plane. Straight: up (the CPlane's
        /// Z), or its Y for a beam along its Z. Planar: a PlanarOrientation in the curve's plane, on
        /// the side that points up the most, or the normal of the curve's plane. Double-curved: an
        /// RMF that starts up.
        /// </summary>
        public static CrossSectionOrientation DefaultOrientation(Curve curve, Plane cplane, PlanarMode mode, double tolerance)
        {
            if (TryGetCurvePlane(curve, tolerance, out Plane plane))
            {
                if (mode == PlanarMode.Normal)
                {
                    // Towards the CPlane's Z; for a curve plane upright on the CPlane, its Y, then X
                    double side = new[] { cplane.ZAxis, cplane.YAxis, cplane.XAxis }
                        .Select(v => v * plane.Normal).First(d => Math.Abs(d) > 1e-3);
                    return new VectorOrientation(side < 0 ? -plane.Normal : plane.Normal);
                }

                double up = new PlanarOrientation(plane)
                    .GetOrientations(curve, curve.DivideByCount(16, true)).Sum(y => y * cplane.ZAxis);
                if (up < -tolerance || (Math.Abs(up) <= tolerance && plane.Normal * cplane.ZAxis < 0))
                    plane.Flip();
                return new PlanarOrientation(plane);
            }

            var start = curve.TangentAtStart.IsParallelTo(cplane.ZAxis, 1e-3) != 0 ? cplane.YAxis : cplane.ZAxis;
            return curve.IsLinear(tolerance) ? new VectorOrientation(start) : new RmfOrientation(start);
        }

        /// <summary>
        /// Orientation of an existing beam, from its label's Y-axis. For a planar curve: a
        /// PlanarOrientation in the curve's plane, or its normal if the label's Y is nearer to that.
        /// </summary>
        public static CrossSectionOrientation LabelOrientation(Curve curve, Plane label, double tolerance)
        {
            // If the axis was turned onto the label's Y, the old X is across it
            var y = curve.TangentAtStart.IsParallelTo(label.YAxis, 1e-3) != 0 ? label.XAxis : label.YAxis;

            if (TryGetCurvePlane(curve, tolerance, out Plane plane))
            {
                double across = y * plane.Normal;
                double along = y * new PlanarOrientation(plane).GetOrientation(curve, curve.Domain.Min);

                if (Math.Abs(across) > Math.Abs(along))
                    return new VectorOrientation(across < 0 ? -plane.Normal : plane.Normal);

                if (along < 0) plane.Flip();
                return new PlanarOrientation(plane);
            }

            return curve.IsLinear(tolerance) ? new VectorOrientation(y) : new RmfOrientation(y);
        }

        /// <summary>
        /// The plane of a planar curve that isn't straight.
        /// </summary>
        public static bool TryGetCurvePlane(Curve curve, double tolerance, out Plane plane)
        {
            plane = Plane.Unset;
            return !curve.IsLinear(tolerance) && curve.TryGetPlane(out plane, tolerance);
        }

        public static Plane ActiveCPlane(RhinoDoc doc) =>
            doc.Views.ActiveView?.ActiveViewport.ConstructionPlane() ?? Plane.WorldXY;

        /// <summary>
        /// Label plane: at the start, X along the axis, Y along the section's height.
        /// </summary>
        public static Plane LabelPlane(Beam beam)
        {
            var t0 = beam.Centreline.Domain.Min;
            return new Plane(beam.Centreline.PointAt(t0), beam.Centreline.TangentAt(t0), beam.Orientation.GetOrientation(beam.Centreline, t0));
        }

        /// <summary>
        /// Build a beam and its Brep from a centreline. Null, with a message, if the Brep fails.
        /// </summary>
        public static Beam? Build(RhinoDoc doc, string id, Curve centreline, CrossSectionOrientation orientation, int width, int height, out Brep? brep, out string? error)
        {
            error = null;
            brep = null;

            if (HasKinks(centreline, doc.ModelAngleToleranceRadians))
                RhinoApp.WriteLine($"{id}: the centreline has kinks; the beam goes round them smoothly.");

            var beam = new Beam { Centreline = centreline, Orientation = orientation, Width = width, Height = height };
            try { brep = beam.ToBrep(); }
            catch (Exception e) { error = e.Message; }

            if (brep == null || !brep.IsValid)
            {
                error = $"{id}: couldn't make the beam's Brep{(error != null ? $" ({error})" : "")}.";
                return null;
            }

            return beam;
        }

        /// <summary>
        /// Add a beam to the document as a component: label, Axis and Geometry, grouped and named.
        /// </summary>
        public static Guid Add(RhinoDoc doc, string id, Beam beam, Brep brep)
        {
            int width = (int)Math.Round(beam.Width), height = (int)Math.Round(beam.Height);
            var type = BeamType(width, height);
            var component = new Component(type, id, LabelPlane(beam));

            component.ReplaceMember(new ComponentMember(new LayerInfo("Geometry", type.LayerColor), new List<GeometryBase> { brep }, doc.CreateDefaultAttributes()));
            component.ReplaceMember(new ComponentMember(new LayerInfo("Axis", type.LayerColor), new List<GeometryBase> { beam.Centreline }, doc.CreateDefaultAttributes()));

            var attr = component.AttributeCollection[component.ID];
            attr.SetUserString("width", $"{width}");
            attr.SetUserString("height", $"{height}");
            attr.SetUserString("length", $"{Math.Round(beam.Centreline.GetLength())}");
            attr.SetUserString("orientation", beam.Orientation.ToString());

            return RHDoc.AddToRhinoDoc(component, doc, true);
        }

        /// <summary>
        /// The beam's centreline: its Axis member.
        /// </summary>
        public static Curve GetAxis(IComponent component, RhinoDoc doc) =>
            Utility.GetMember(component, "Axis", doc).OfType<Curve>().FirstOrDefault();

        private static bool HasKinks(Curve curve, double angleTolerance)
        {
            double t0 = curve.Domain.Min, t1 = curve.Domain.Max;
            while (curve.GetNextDiscontinuity(Continuity.G1_continuous, t0, t1, Math.Cos(angleTolerance), 1e-6, out double t))
            {
                if (t >= t1) break;
                return true;
            }
            return false;
        }
    }
}
