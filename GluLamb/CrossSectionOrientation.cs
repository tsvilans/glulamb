/*
 * GluLamb
 * A constrained glulam modelling toolkit.
 * Copyright 2020 Tom Svilans
 * 
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 * 
 *     http://www.apache.org/licenses/LICENSE-2.0
 * 
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 * 
 */

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

using Rhino.Geometry;
using Rhino.Collections;

using GluLamb.Numerics;

namespace GluLamb
{
    [Serializable]
    public abstract class CrossSectionOrientation
    {
        public abstract Vector3d GetOrientation(Curve crv, double t);

        public Vector3d GetOrientation(Curve crv, Point3d pt)
        {
            double t;
            crv.ClosestPoint(pt, out t);
            return GetOrientation(crv, t);
        }

        public abstract Vector3d[] GetOrientations(Curve crv, IList<double> t);

        public abstract void Remap(Curve old_curve, Curve new_curve);

        public virtual CrossSectionOrientation[] Split(IList<double> t)
        {
            CrossSectionOrientation[] new_orientations = new CrossSectionOrientation[t.Count + 1];
            for (int i = 0; i < new_orientations.Length; ++i)
            {
                new_orientations[i] = this.Duplicate();
            }

            return new_orientations;
        }

        public virtual bool IsConstant()
        {
            return false;
        }

        public abstract CrossSectionOrientation Join(CrossSectionOrientation orientation);

        public virtual CrossSectionOrientation Duplicate()
        {
            throw new NotImplementedException();
        }

        public virtual CrossSectionOrientation Trim(Interval domain)
        {
            return this.Duplicate();
        }

        public abstract void Transform(Transform x);

        public abstract object GetDriver();

        /// <summary>
        /// The part of a vector perpendicular to the curve, as a unit vector. Throws if the vector
        /// is zero or parallel to the curve: it gives no section direction there.
        /// </summary>
        protected Vector3d NormalizeVector(Curve crv, double t, Vector3d v)
        {
            v.Unitize();
            Vector3d tan = crv.TangentAt(t);
            Vector3d xprod = Vector3d.CrossProduct(tan, v);

            Vector3d y = Vector3d.CrossProduct(xprod, tan);
            if (xprod.IsTiny() || !y.Unitize())
                throw new InvalidOperationException($"{this}: the orientation vector is zero or parallel to the curve at parameter {t:0.###}.");

            return y;
        }

        /// <summary>
        /// Default orientation of a curve, relative to a reference plane (the world XY plane, or a
        /// construction plane). Straight: the reference's Z, or its Y for a curve along its Z.
        /// Planar: a PlanarOrientation in the curve's plane, on the side that points along the
        /// reference's Z the most. Double-curved: an RMF that starts like a straight one.
        /// </summary>
        /// <param name="alongNormal">For a planar curve, use the normal of its plane instead.</param>
        public static CrossSectionOrientation CreateDefault(Curve curve, Plane reference, double tolerance, bool alongNormal = false)
        {
            if (TryGetCurvePlane(curve, tolerance, out Plane plane))
            {
                if (alongNormal)
                {
                    // Towards the reference's Z; for a curve plane upright on the reference, its Y, then X
                    double side = new[] { reference.ZAxis, reference.YAxis, reference.XAxis }
                        .Select(v => v * plane.Normal).First(d => Math.Abs(d) > 1e-3);
                    return new VectorOrientation(side < 0 ? -plane.Normal : plane.Normal);
                }

                double up = new PlanarOrientation(plane)
                    .GetOrientations(curve, curve.DivideByCount(16, true)).Sum(y => y * reference.ZAxis);
                if (up < -tolerance || (Math.Abs(up) <= tolerance && plane.Normal * reference.ZAxis < 0))
                    plane.Flip();
                return new PlanarOrientation(plane);
            }

            var start = curve.TangentAtStart.IsParallelTo(reference.ZAxis, 1e-3) != 0 ? reference.YAxis : reference.ZAxis;
            return curve.IsLinear(tolerance) ? new VectorOrientation(start) : new RmfOrientation(start);
        }

        /// <summary>
        /// Orientation of a curve from the section's Y-axis at its start. Planar: a
        /// PlanarOrientation in the curve's plane, or the plane's normal if the Y-axis is nearer to
        /// that. Straight: the Y-axis. Double-curved: an RMF from it.
        /// </summary>
        /// <param name="start">Plane with the section's Y-axis on its Y-axis. Its X-axis (the curve's
        /// old direction) is used if the curve now runs along the Y-axis.</param>
        public static CrossSectionOrientation FromStartPlane(Curve curve, Plane start, double tolerance)
        {
            var y = curve.TangentAtStart.IsParallelTo(start.YAxis, 1e-3) != 0 ? start.XAxis : start.YAxis;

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
        /// The plane of a planar curve. False for a straight curve, which has no single plane.
        /// </summary>
        public static bool TryGetCurvePlane(Curve curve, double tolerance, out Plane plane)
        {
            plane = Plane.Unset;
            return !curve.IsLinear(tolerance) && curve.TryGetPlane(out plane, tolerance);
        }
    }

    /// <summary>
    /// An orientation consisting of a single direction vector. The 
    /// vector should not be parallel to the curve at any point.
    /// </summary>
    [Serializable]
    public class VectorOrientation : CrossSectionOrientation
    {
        private Vector3d m_vector;

        public VectorOrientation(Vector3d v)
        {
            m_vector = v;
        }

        public override string ToString()
        {
            return "VectorOrientation";
        }

        public override Vector3d GetOrientation(Curve crv, double t)
        {
            return NormalizeVector(crv, t, m_vector);
        }

        public override Vector3d[] GetOrientations(Curve crv, IList<double> t)
        {
            return t.Select(x => GetOrientation(crv, x)).ToArray();
        }

        public override void Remap(Curve old_curve, Curve new_curve)
        {
            return;
        }

        public override CrossSectionOrientation Duplicate()
        {
            return new VectorOrientation(m_vector);
        }

        public override object GetDriver()
        {
            return m_vector;
        }

        public override CrossSectionOrientation Join(CrossSectionOrientation orientation)
        {
            throw new NotImplementedException();
        }

        public override void Transform(Transform x)
        {
            m_vector.Transform(x);
        }

        public override bool IsConstant() => true;
    }

    /// <summary>
    /// Simple class to group together curve parameter, direction vector, and angular offset
    /// for the VectorListOrientation class.
    /// </summary>
    [Serializable]
    public struct VectorParameter : IComparable, IComparable<VectorParameter>, IComparable<double>
    {
        public Vector3d Direction;
        public double Parameter;
        public double AngularOffset;

        public static VectorParameter Unset => new VectorParameter { Parameter = double.NaN, AngularOffset = double.NaN, Direction = Vector3d.Unset };

        public void CalculateAngularOffset(Curve curve)
        {
            Plane RMF;
            if (Math.Abs(Parameter - curve.Domain.Min) < Globals.Tolerance)
                RMF = curve.GetPerpendicularFrames(new double[] { curve.Domain.Min, curve.Domain.Max }).First();
            else if (Math.Abs(Parameter - curve.Domain.Max) < Globals.Tolerance)
                RMF = curve.GetPerpendicularFrames(new double[] { curve.Domain.Min, curve.Domain.Max }).Last();
            else if (Parameter > curve.Domain.Min)
                RMF = curve.GetPerpendicularFrames(new double[] { curve.Domain.Min, Parameter }).Last();
            else
                RMF = curve.GetPerpendicularFrames(new double[] { Parameter, curve.Domain.Max }).First();

            //curve.PerpendicularFrameAt(Parameter, out Plane RMF);
            AngularOffset = Vector3d.VectorAngle(RMF.YAxis, Direction, RMF);
        }

        public int CompareTo(VectorParameter vp)
        {
            if (vp.Parameter == double.NaN) return 1;

            if (Parameter == vp.Parameter) return 0;

            return Parameter > vp.Parameter ? 1 : -1;
        }

        public int CompareTo(double t)
        {
            if (Parameter == t) return 0;
            return Parameter > t ? 1 : -1;
        }

        public int CompareTo(object obj)
        {
            return Parameter.CompareTo(obj);
        }

        public VectorParameter Duplicate() => new VectorParameter { Parameter = Parameter, Direction = Direction, AngularOffset = AngularOffset };

    }

    public class VectorParameterComparer : IComparer<VectorParameter>
    {
        public int Compare(VectorParameter x, VectorParameter y)
        {
            return x.CompareTo(y.Parameter);
        }
        public int Compare(VectorParameter x, double y)
        {
            return x.CompareTo(y);
        }
    }


    /// <summary>
    /// An orientation consisting of a list of vectors arranged at specific parameters
    /// along a curve. Vectors should be perpendicular to the curve upon input, 
    /// otherwise it might give funny results.
    /// </summary>
    [Serializable]
    public class VectorListOrientation : CrossSectionOrientation
    {
        protected VectorParameter[] m_guides;
        protected Curve m_curve;

        public List<Vector3d> Vectors { get { return m_guides.Select(x => x.Direction).ToList(); } }
        public List<double> Parameters { get { return m_guides.Select(x => x.Parameter).ToList(); } }
        public List<double> AngularOffsets { get { return m_guides.Select(x => x.AngularOffset).ToList(); } }

        public VectorListOrientation(Curve curve, IList<VectorParameter> guides)
        {
            m_guides = new VectorParameter[guides.Count];
            Array.Copy(guides.ToArray(), m_guides, guides.Count);
            m_curve = curve;

            //RecalculateVectors();

            for (int i = 0; i < m_guides.Length; ++i)
            {
                if (m_guides[i].AngularOffset == double.NaN)
                {
                    //m_guides[i].CalculateAngularOffset(curve);
                }
            }

            if (m_guides.Length > 1)
                for (int i = 1; i < m_guides.Length; ++i)
                {
                    /*
                    double diff = m_guides[i].AngularOffset - m_guides[i - 1].AngularOffset;
                    if (Math.Abs(diff) > Math.PI)
                    {
                        m_guides[i].AngularOffset -= Constants.Tau * Math.Sign(diff); ;
                    }
                    */

                    if (m_guides[i].AngularOffset - m_guides[i - 1].AngularOffset > Math.PI)
                        m_guides[i].AngularOffset -= Constants.Tau;
                    else if (m_guides[i].AngularOffset - m_guides[i - 1].AngularOffset < -Math.PI)
                        m_guides[i].AngularOffset += Constants.Tau;

                }

            Array.Sort(m_guides, (a, b) => a.Parameter.CompareTo(b.Parameter));
        }

        public override string ToString()
        {
            return "VectorListOrientation";
        }

        public VectorListOrientation(Curve curve, IList<Plane> planes)
        {
            m_curve = curve;
            m_guides = new VectorParameter[planes.Count];

            //Plane[] RMFs = curve.GetPerpendicularFrames(parameters);

            //Plane RMF;
            int index = 0;
            for (int i = 0; i < planes.Count; ++i)
            {
                curve.ClosestPoint(planes[i].Origin, out double parameter);
                //RMF = curve.GetPerpendicularFrames(new double[] { curve.Domain.Min, parameters[i] })[1];
                //curve.PerpendicularFrameAt(parameters[i], out RMF);
                m_guides[index] = new VectorParameter { Direction = planes[i].YAxis, Parameter = parameter, AngularOffset = double.NaN };
                m_guides[index].CalculateAngularOffset(curve);
                index++;
            }

            Array.Resize(ref m_guides, index);

            if (index > 0)
            {
                for (int i = 1; i < index; ++i)
                {
                    double diff = m_guides[i].AngularOffset - m_guides[i - 1].AngularOffset;
                    if (Math.Abs(diff) > Math.PI)
                    {
                        m_guides[i].AngularOffset -= Constants.Tau * Math.Sign(diff); ;
                    }
                }
            }
            else
                throw new Exception("No valid vectors or parameters.");

            Array.Sort(m_guides, (a, b) => a.Parameter.CompareTo(b.Parameter));

            RecalculateVectors();
        }

        public VectorListOrientation(Curve curve, IList<double> parameters, IList<Vector3d> vectors)
        {
            int N = Math.Min(parameters.Count, vectors.Count);

            m_curve = curve;
            m_guides = new VectorParameter[N];

            //Plane[] RMFs = curve.GetPerpendicularFrames(parameters);

            //Plane RMF;
            int index = 0;
            for (int i = 0; i < N; ++i)
            {
                if (vectors[i].IsValid && !vectors[i].IsZero)
                {
                    //RMF = curve.GetPerpendicularFrames(new double[] { curve.Domain.Min, parameters[i] })[1];
                    //curve.PerpendicularFrameAt(parameters[i], out RMF);
                    m_guides[index] = new VectorParameter { Direction = vectors[i], Parameter = parameters[i], AngularOffset = double.NaN };
                    m_guides[index].CalculateAngularOffset(curve);
                    index++;
                }
            }

            Array.Resize(ref m_guides, index);

            if (index > 0)
            {
                for (int i = 1; i < index; ++i)
                {
                    double diff = m_guides[i].AngularOffset - m_guides[i - 1].AngularOffset;
                    if (Math.Abs(diff) > Math.PI)
                    {
                        m_guides[i].AngularOffset -= Constants.Tau * Math.Sign(diff); ;
                    }

                    /*
                    if ((m_guides[i].AngularOffset - m_guides[i - 1].AngularOffset) > Math.PI)
                        m_guides[i].AngularOffset -= Constants.Tau;
                    else if ((m_guides[i].AngularOffset - m_guides[i - 1].AngularOffset) < -Math.PI)
                        m_guides[i].AngularOffset += Constants.Tau;
                    */
                }
            }
            else
                throw new Exception("No valid vectors or parameters.");

            Array.Sort(m_guides, (a, b) => a.Parameter.CompareTo(b.Parameter));

            RecalculateVectors();
        }

        public override Vector3d GetOrientation(Curve curve, double t)
        {
            double angle;
            if (t <= m_guides.First().Parameter)
            {
                angle = m_guides.First().AngularOffset;
            }
            else if (t >= m_guides.Last().Parameter)
            {
                angle = m_guides.Last().AngularOffset;
            }

            int res = Array.BinarySearch(m_guides.ToArray(), t);

            int max = m_guides.Length - 1;
            double mu;

            if (res < 0)
            {
                res = ~res;
                res--;
            }

            if (res >= 0 && res < max)
            {
                mu = (t - m_guides[res].Parameter) / (m_guides[res + 1].Parameter - m_guides[res].Parameter);
                angle = Interpolation.Lerp(m_guides[res].AngularOffset, m_guides[res + 1].AngularOffset, mu);
            }
            else if (res < 0)
            {
                angle = m_guides.First().AngularOffset;
            }
            else if (res >= max)
            {
                angle = m_guides.Last().AngularOffset;
            }
            else
            {
                throw new Exception("It shouldn't come to this...");
                //angle = 0.0;
            }

            Plane RMF;

            if (Math.Abs(t - curve.Domain.Min) < Globals.Tolerance)
                RMF = curve.GetPerpendicularFrames(new double[] { curve.Domain.Min, curve.Domain.Max }).First();
            else if (Math.Abs(t - curve.Domain.Max) < Globals.Tolerance)
                RMF = curve.GetPerpendicularFrames(new double[] { curve.Domain.Min, curve.Domain.Max }).Last();
            else if (t > curve.Domain.Min)
                RMF = curve.GetPerpendicularFrames(new double[] { curve.Domain.Min, t }).Last();
            else
                RMF = curve.GetPerpendicularFrames(new double[] { t, curve.Domain.Max }).First();

            //crv.PerpendicularFrameAt(t, out RMF);
            Vector3d vec = RMF.YAxis;

            vec.Transform(Rhino.Geometry.Transform.Rotation(angle, RMF.ZAxis, RMF.Origin));

            return NormalizeVector(curve, t, vec);
        }

        /// <summary>
        /// This particular one can be optimized as in the older FreeformGlulam code
        /// </summary>
        /// <param name="crv"></param>
        /// <param name="t"></param>
        /// <returns></returns>
        public override Vector3d[] GetOrientations(Curve crv, IList<double> t)
        {
            return t.Select(x => GetOrientation(crv, x)).ToArray();
        }

        public override void Remap(Curve old_curve, Curve new_curve)
        {
            Point3d pt;
            double t;
            for (int i = 0; i < m_guides.Length; ++i)
            {
                pt = old_curve.PointAt(m_guides[i].Parameter);
                new_curve.ClosestPoint(pt, out t);

                m_guides[i].Parameter = t;
                m_guides[i].CalculateAngularOffset(new_curve);
            }

            Array.Sort(m_guides, (a, b) => a.Parameter.CompareTo(b.Parameter));

            while (m_guides[0].AngularOffset > Math.PI)
                m_guides[0].AngularOffset -= Math.PI * 2;
            while (m_guides[0].AngularOffset < -Math.PI)
                m_guides[0].AngularOffset += Math.PI * 2;

            for (int i = 1; i < m_guides.Length; ++i)
            {
                while (m_guides[i].AngularOffset - m_guides[i - 1].AngularOffset < -Math.PI)
                    m_guides[i].AngularOffset += Math.PI * 2;
                while (m_guides[i].AngularOffset - m_guides[i - 1].AngularOffset > Math.PI)
                    m_guides[i].AngularOffset -= Math.PI * 2;
            }

        }

        public override CrossSectionOrientation Duplicate()
        {
            return new VectorListOrientation(m_curve, m_guides);
        }

        public override CrossSectionOrientation Trim(Interval domain)
        {
            if (domain.IsDecreasing)
                domain.Swap();

            int plusMin = 0, plusMax = 0;

            if (domain.Min > m_curve.Domain.Min)
                plusMin++;
            if (domain.Max < m_curve.Domain.Max)
                plusMax++;


            int iMin = Array.BinarySearch(m_guides, domain.Min);

            if (iMin < 0)
                iMin = ~iMin;

            int iMax = Array.BinarySearch(m_guides, domain.Max);

            if (iMax < 0)
                iMax = ~iMax;
            else
                iMax++;

            int length = iMax - iMin + plusMin + plusMax;

            VectorParameter[] vp = new VectorParameter[length];
            Array.Copy(m_guides, iMin, vp, plusMin, iMax - iMin);

            if (plusMin > 0)
            {
                vp[0] = new VectorParameter { Parameter = domain.Min, Direction = GetOrientation(m_curve, domain.Min) };
                vp[0].CalculateAngularOffset(m_curve);
            }
            if (plusMax > 0)
            {
                vp[vp.Length - 1] = new VectorParameter { Parameter = domain.Max, Direction = GetOrientation(m_curve, domain.Max) };
                vp[vp.Length - 1].CalculateAngularOffset(m_curve);
            }

            return new VectorListOrientation(m_curve, vp);
        }

        public override CrossSectionOrientation[] Split(IList<double> t)
        {
            CrossSectionOrientation[] new_orientations = new CrossSectionOrientation[t.Count + 1];

            if (t.Count < 1)
            {
                new_orientations[0] = this.Duplicate();
                return new_orientations;
            }

            int prev = 0;
            double prev_param = 0.0;
            bool flag = false;

            VectorParameter[] new_guides;

            int index = 0;
            foreach (double param in t)
            {
                int res = Array.BinarySearch(m_guides, param);

                if (res < 0)
                {
                    res = ~res;

                    new_guides = new VectorParameter[res - prev + 1];
                    Array.Copy(m_guides, prev, new_guides, 0, res - prev);

                    new_guides[new_guides.Length - 1] = new VectorParameter { Parameter = param, Direction = GetOrientation(m_curve, param) };
                    new_guides[new_guides.Length - 1].CalculateAngularOffset(m_curve);

                    if (prev > 0 || flag)
                    {
                        VectorParameter[] temp = new VectorParameter[new_guides.Length + 1];
                        temp[0] = new VectorParameter { Parameter = prev_param, Direction = GetOrientation(m_curve, prev_param) };
                        temp[0].CalculateAngularOffset(m_curve);

                        Array.Copy(new_guides, 0, temp, 1, new_guides.Length);
                        new_guides = temp;
                    }

                    new_orientations[index] = new VectorListOrientation(
                        m_curve,
                        new_guides);

                    prev_param = param;
                    prev = res;
                    flag = true;
                }
                else
                {
                    new_guides = new VectorParameter[res - prev + 1];
                    Array.Copy(m_guides, prev, new_guides, 0, res - prev + 1);

                    new_orientations[index] = new VectorListOrientation(
                        m_curve,
                        new_guides);

                    prev = res;
                }

                index++;
            }

            new_guides = new VectorParameter[m_guides.Length - prev + 1];
            Array.Copy(m_guides, prev, new_guides, 1, m_guides.Length - prev);

            new_guides[0] = new VectorParameter { Parameter = t.Last(), Direction = GetOrientation(m_curve, t.Last()) };
            new_guides[0].CalculateAngularOffset(m_curve);

            new_orientations[index] = new VectorListOrientation(
                m_curve,
                new_guides);

            return new_orientations;
        }

        public Curve GetCurve()
        {
            return m_curve;
        }

        /// <summary>
        /// If the orientation vectors along the curve all lie in one plane (within an angle
        /// tolerance), the PlanarOrientation that gives the same vectors. Checks the vectors at the
        /// guides and at evenly spaced samples along the curve.
        /// </summary>
        /// <param name="curve">Curve the orientation is used with.</param>
        /// <param name="angleTolerance">Largest angle (radians) between a vector and the plane, and
        /// between a vector and the PlanarOrientation's vector.</param>
        /// <param name="planar">The equivalent orientation, or null.</param>
        /// <param name="samples">Number of samples along the curve, besides the guides.</param>
        public bool TryGetPlanarOrientation(Curve curve, double angleTolerance, out PlanarOrientation planar, int samples = 20)
        {
            planar = null;
            if (curve == null || m_guides.Length < 1) return false;

            var tt = new List<double>(m_guides.Select(x => x.Parameter));
            tt.AddRange(curve.DivideByCount(Math.Max(1, samples), true));
            var vectors = GetOrientations(curve, tt);

            // Normal of the plane through the origin that fits the vectors best: the eigenvector of
            // the smallest eigenvalue of their scatter matrix
            var m = new double[3, 3];
            foreach (var v in vectors)
            {
                var u = v; u.Unitize();
                m[0, 0] += u.X * u.X; m[0, 1] += u.X * u.Y; m[0, 2] += u.X * u.Z;
                m[1, 1] += u.Y * u.Y; m[1, 2] += u.Y * u.Z; m[2, 2] += u.Z * u.Z;
            }
            m[1, 0] = m[0, 1]; m[2, 0] = m[0, 2]; m[2, 1] = m[1, 2];
            SymmetricEigen.Decompose3(m, out _, out Vector3d[] axes);
            var normal = axes[2];

            // The planar orientation's vector is tangent x normal; it has to match each vector up to
            // one sign for the whole curve
            double cosTolerance = Math.Cos(angleTolerance);
            int sign = 0;
            for (int i = 0; i < tt.Count; ++i)
            {
                var v = vectors[i]; v.Unitize();
                var p = Vector3d.CrossProduct(curve.TangentAt(tt[i]), normal);
                if (!p.Unitize()) return false;

                double dot = v * p;
                if (Math.Abs(dot) < cosTolerance) return false;

                int s = Math.Sign(dot);
                if (sign == 0) sign = s;
                else if (s != sign) return false;
            }

            if (sign < 0) normal.Reverse();
            planar = new PlanarOrientation(new Plane(curve.PointAtStart, normal));
            return true;
        }


        public override object GetDriver()
        {
            return m_guides;
        }

        public void RecalculateVectors()
        {
            for (int i = 0; i < m_guides.Length; ++i)
            {
                m_guides[i].Direction.Unitize();
                m_guides[i].Direction = NormalizeVector(m_curve, m_guides[i].Parameter, m_guides[i].Direction);
            }
        }

        public override CrossSectionOrientation Join(CrossSectionOrientation orientation)
        {
            if (orientation is VectorListOrientation)
            {
                VectorListOrientation vlo = orientation as VectorListOrientation;
                VectorParameter[] temp = new VectorParameter[m_guides.Length + vlo.m_guides.Length];
                Array.Copy(m_guides, temp, m_guides.Length);
                Array.Copy(vlo.m_guides, 0, temp, m_guides.Length, vlo.m_guides.Length);
                Array.Sort(temp, (a, b) => a.Parameter.CompareTo(b.Parameter));

                m_guides = temp;
            }

            return this.Duplicate();
        }

        public override void Transform(Transform x)
        {
            for (int i = 0; i < m_guides.Length; ++i)
            {
                m_guides[i].Direction.Transform(x);
            }
        }
    }


    [Serializable]
    public class SurfaceOrientation : CrossSectionOrientation
    {
        private Brep m_surface;

        public SurfaceOrientation(Brep srf)
        {
            m_surface = srf;
        }

        public override string ToString()
        {
            return "SurfaceOrientation";
        }

        public override Vector3d GetOrientation(Curve crv, double t)
        {
            Point3d pt = crv.PointAt(t);
            double u, v;
            ComponentIndex ci;
            Point3d cp;
            Vector3d normal;

            m_surface.ClosestPoint(pt, out cp, out ci, out u, out v, 0, out normal);

            if (ci.ComponentIndexType == ComponentIndexType.BrepEdge)
            {
                int fi = m_surface.Edges[ci.Index].AdjacentFaces().First();
                m_surface.Faces[fi].ClosestPoint(cp, out u, out v);
                normal = m_surface.Faces[fi].NormalAt(u, v);
            }
            else if (ci.ComponentIndexType == ComponentIndexType.BrepVertex)
            {
                int ei = m_surface.Vertices[ci.Index].EdgeIndices().First();
                int fi = m_surface.Edges[ei].AdjacentFaces().First();
                m_surface.Faces[fi].ClosestPoint(cp, out u, out v);
                normal = m_surface.Faces[fi].NormalAt(u, v);
            }

            return NormalizeVector(crv, t, normal);
        }


        public override Vector3d[] GetOrientations(Curve crv, IList<double> t)
        {
            return t.Select(x => GetOrientation(crv, x)).ToArray();
        }

        public override void Remap(Curve old_curve, Curve new_curve)
        {
            return;
        }

        public override CrossSectionOrientation Duplicate()
        {
            return new SurfaceOrientation(m_surface);
        }


        public override object GetDriver()
        {
            return m_surface;
        }

        public override CrossSectionOrientation Join(CrossSectionOrientation orientation)
        {
            return this.Duplicate();
        }

        public override void Transform(Transform x)
        {
            return;
        }

        public override bool IsConstant() => m_surface.Faces.Count < 2 && m_surface.Faces[0].IsPlanar();
    }

    [Serializable]
    public class RailCurveOrientation : CrossSectionOrientation
    {
        private Curve m_curve;
        private bool m_closest;

        /// <summary>
        /// Use the closest curve point. Otherwise, use the same parameter
        /// or curve length.
        /// </summary>
        public bool ClosestPoint
        {
            get { return m_closest; }
            set { m_closest = value; }
        }

        public RailCurveOrientation(Curve curve)
        {
            m_curve = curve.DuplicateCurve();
            m_closest = true;
        }
        public override string ToString()
        {
            return "RailCurveOrientation";
        }

        public override Vector3d GetOrientation(Curve crv, double t)
        {
            Vector3d v;
            Point3d pt = crv.PointAt(t);
            if (m_closest)
            {
                double t2;
                m_curve.ClosestPoint(pt, out t2);
                v = m_curve.PointAt(t2) - pt;
            }
            else
            {
                v = m_curve.PointAt(t) - pt;
            }

            return NormalizeVector(crv, t, v);
        }

        public override Vector3d[] GetOrientations(Curve crv, IList<double> t)
        {
            return t.Select(x => GetOrientation(crv, x)).ToArray();
        }

        public override void Remap(Curve old_curve, Curve new_curve)
        {
            //m_curve.Reverse();
        }

        public override CrossSectionOrientation Duplicate()
        {
            return new RailCurveOrientation(m_curve);
        }

        public override object GetDriver()
        {
            return m_curve;
        }

        public override CrossSectionOrientation Join(CrossSectionOrientation orientation)
        {
            return this.Duplicate();
        }

        public override void Transform(Transform x)
        {
            return;
        }
    }

    /// <summary>
    /// Orientation that does nothing. Direction vector is the 
    /// normalized curvature vector of the queried curve (Frenet-Serret 
    /// Frame). If querying multiple orientations, the vectors
    /// are reverse if necessary to avoid flips.
    /// </summary>
    [Serializable]
    public class KCurveOrientation : CrossSectionOrientation
    {

        public KCurveOrientation()
        {
        }

        public override string ToString()
        {
            return "KCurveOrientation";
        }

        public override Vector3d GetOrientation(Curve crv, double t)
        {
            Vector3d k = crv.CurvatureAt(t);
            k.Unitize();
            return k;
        }
        public override Vector3d[] GetOrientations(Curve crv, IList<double> t)
        {
            var v = t.Select(x => GetOrientation(crv, x)).ToArray();
            if (t.Count > 0)
                for (int i = 1; i < v.Length; ++i)
                {
                    if (v[i] * v[i - 1] < 0)
                        v[i].Reverse();
                }

            return v;
        }

        public override void Remap(Curve old_curve, Curve new_curve)
        {
            return;
        }

        public override CrossSectionOrientation Duplicate()
        {
            return new KCurveOrientation();
        }


        public override object GetDriver()
        {
            return null;
        }

        public override CrossSectionOrientation Join(CrossSectionOrientation orientation)
        {
            return this.Duplicate();
        }

        public override void Transform(Transform x)
        {
            return;
        }

        public override bool IsConstant() => true;
    }

    /// <summary>
    /// Orientation that uses the rotation minimizing frame of the curve. 
    /// Direction vector is the Y-axis of the RMF. With a start vector, the
    /// RMF is turned about the curve so that its Y-axis at the start of the
    /// curve lies along the start vector.
    /// </summary>
    [Serializable]
    public class RmfOrientation : CrossSectionOrientation
    {
        /// <summary>
        /// Y-axis at the start of the curve. Unset: the curve's own RMF.
        /// </summary>
        public Vector3d StartVector = Vector3d.Unset;

        public RmfOrientation()
        {
        }

        public RmfOrientation(Vector3d start)
        {
            StartVector = start;
        }

        public override string ToString()
        {
            return "RmfOrientation";
        }

        /// <summary>
        /// Turn from the RMF's Y-axis at the start (frame0) to the start vector, about the tangent.
        /// </summary>
        private double StartAngle(Plane frame0)
        {
            if (!StartVector.IsValid || StartVector.IsTiny()) return 0;

            var v = StartVector - frame0.ZAxis * (StartVector * frame0.ZAxis);
            if (v.IsTiny()) return 0;

            return Vector3d.VectorAngle(frame0.YAxis, v, frame0);
        }

        private static Vector3d Turn(Plane frame, double angle)
        {
            var y = frame.YAxis;
            if (angle != 0) y.Rotate(angle, frame.ZAxis);
            return y;
        }

        public override Vector3d GetOrientation(Curve crv, double t)
        {
            crv.Domain.MakeIncreasing();

            Plane[] frames;
            int i;
            if (t <= crv.Domain.Min)
            {
                frames = crv.GetPerpendicularFrames(new double[] { t, crv.Domain.Max });
                i = 0;
            }
            else
            {
                frames = crv.GetPerpendicularFrames(new double[] { crv.Domain.Min, t });
                i = 1;
            }

            return Turn(frames[i], StartAngle(frames[0]));
        }

        public override Vector3d[] GetOrientations(Curve crv, IList<double> t)
        {
            var sorted_t = t.OrderBy(x => x).Where(y => crv.Domain.IncludesParameter(y)).ToList();

            // Frames start at the curve's start, so the start vector applies there
            bool prepend = sorted_t.Count == 0 || sorted_t[0] > crv.Domain.Min;
            if (prepend) sorted_t.Insert(0, crv.Domain.Min);

            try
            {
                Plane[] planes = crv.GetPerpendicularFrames(sorted_t);
                double angle = StartAngle(planes[0]);
                return planes.Skip(prepend ? 1 : 0).Select(x => Turn(x, angle)).ToArray();
            }
            catch
            {
                throw new Exception("RmfOrientation::GetOrientations() failed.");
            }
        }

        public override void Remap(Curve old_curve, Curve new_curve)
        {
            return;
        }

        public override CrossSectionOrientation Duplicate()
        {
            return new RmfOrientation(StartVector);
        }

        public override CrossSectionOrientation[] Split(IList<double> t)
        {
            CrossSectionOrientation[] new_orientations = new CrossSectionOrientation[t.Count + 1];
            for (int i = 0; i < new_orientations.Length; ++i)
            {
                new_orientations[i] = this.Duplicate();
            }

            return new_orientations;
        }

        public override object GetDriver()
        {
            return null;
        }

        public override CrossSectionOrientation Join(CrossSectionOrientation orientation)
        {
            return this.Duplicate();
        }

        public override void Transform(Transform x)
        {
            if (StartVector.IsValid) StartVector.Transform(x);
        }

        public override bool IsConstant() => true;

    }

    [Serializable]
    public class PlanarOrientation : CrossSectionOrientation
    {
        public Plane Plane;
        public PlanarOrientation(Plane plane)
        {
            Plane = plane;
        }

        public override string ToString()
        {
            return "PlanarOrientation";
        }

        public override Vector3d GetOrientation(Curve crv, double t)
        {
            return Vector3d.CrossProduct(crv.TangentAt(t), Plane.Normal);
        }
        public override Vector3d[] GetOrientations(Curve crv, IList<double> t)
        {
            return t.Select(x => Vector3d.CrossProduct(crv.TangentAt(x), Plane.Normal)).ToArray();
        }

        public override void Remap(Curve old_curve, Curve new_curve)
        {
            return;
        }

        public override CrossSectionOrientation Duplicate()
        {
            return new PlanarOrientation(Plane);
        }

        public override CrossSectionOrientation[] Split(IList<double> t)
        {
            CrossSectionOrientation[] new_orientations = new CrossSectionOrientation[t.Count + 1];
            for (int i = 0; i < new_orientations.Length; ++i)
            {
                new_orientations[i] = this.Duplicate();
            }

            return new_orientations;
        }

        public override object GetDriver()
        {
            return Plane;
        }

        public override CrossSectionOrientation Join(CrossSectionOrientation orientation)
        {
            return this.Duplicate();
        }

        public override void Transform(Transform x)
        {
            Plane.Transform(x);
            return;
        }

        public override bool IsConstant() => true;
    }
}
