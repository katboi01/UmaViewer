using UnityEngine;

namespace Gallop
{
    /// <summary>
    /// CySpring cloth/hair spring solver and skirt evaluation.
    ///
    ///   UpdateCloth      solves a bone chain
    ///   UpdateClothSkirt solves a bone chain kept in front of its skirt panel's knee plane
    ///   UpdateSkirt      updates a skirt panel's opening angle (Evaluation)
    ///
    /// Operand order, float/double rounding and comparisons are deliberate: changing them changes the results.
    /// </summary>
    public static class CySpringSolver
    {
        // Exact values matter: the results depend on these bit patterns.
        private const float StiffnessDivisor = 1000f;
        private const float DragDivisor = 100f;
        private const float GravityDivisor = 10000f;
        private const float FrameDivisor = 30f;
        private const double ForceStep60 = 1.5;
        private const double ForceStep30 = 3.0;
        private const double Pi = 3.1415926535897931;
        private const double TwoPi = 6.283185307179586;
        private const double Deg2Rad = 0.0174532924;     // skirt rotations
        private const double Rad2Deg = 57.29578;         // skirt influence angle
        private const double FullTurnDegrees = 360.0;
        private const float HalfPi = 1.57079637f;
        private const float Epsilon = 1.1920929e-07f;    // FLT_EPSILON
        private const float NoEvaluation = -360f;        // UpdateClothSkirt presets Evaluation to this
        private const int MaxCollisionSlots = 16;

        // ------------------------------------------------------------------ entry points

        /// <summary>
        /// Solves one CySpring bone chain: UpdateClothSkirt when the chain is linked to an enabled skirt panel
        /// (linkSkirtIndex into skirtController.NativeWorkingArray), otherwise UpdateCloth.
        /// </summary>
        public static void UpdateCloth(
            NativeClothWorking[] workings, int count,
            NativeClothCollision[] collisions, int linkSkirtIndex, SkirtController skirtController,
            NativeRootParentWork[] rootParents,
            float stiffnessForceRate, float dragForceRate, float gravityRate,
            float windX, float windY, float windZ, float windStrength, bool collisionSwitch,
            float timescale, bool is60FPS, float moveRate, float addMoveRate, float springRate)
        {
            if (linkSkirtIndex >= 0 && skirtController != null && skirtController.IsEnableSkirt)
            {
                NativeSkirtWorking[] skirts = skirtController.NativeWorkingArray;
                if (skirts != null && (uint)linkSkirtIndex < (uint)skirts.Length)
                {
                    UpdateClothSkirt(workings, count, collisions, ref skirts[linkSkirtIndex], skirtController.NativeArg, rootParents,
                        stiffnessForceRate, dragForceRate, gravityRate, windX, windY, windZ, windStrength, collisionSwitch,
                        timescale, is60FPS, moveRate, addMoveRate, springRate);
                    return;
                }
            }

            UpdateCloth(workings, count, collisions, rootParents,
                stiffnessForceRate, dragForceRate, gravityRate, windX, windY, windZ, windStrength, collisionSwitch,
                timescale, is60FPS, moveRate, addMoveRate, springRate);
        }

        /// <summary>Solves workings[0..count) in place; bones after the first hang off the bone before them.</summary>
        public static void UpdateCloth(
            NativeClothWorking[] workings, int count,
            NativeClothCollision[] collisions, NativeRootParentWork[] rootParents,
            float stiffnessForceRate, float dragForceRate, float gravityRate,
            float windX, float windY, float windZ, float windStrength, bool collisionSwitch,
            float timescale, bool is60FPS, float moveRate, float addMoveRate, float springRate)
        {
            if (workings == null)
                return;

            count = Mathf.Min(count, workings.Length);
            for (int i = 0; i < count; i++)
                workings[i].IsCheckSkirtKnee = 0;

            SolveChain(workings, count, collisions, rootParents,
                stiffnessForceRate, dragForceRate, gravityRate, windX, windY, windZ, windStrength, collisionSwitch,
                timescale, is60FPS, moveRate, addMoveRate, springRate);
        }

        /// <summary>
        /// Evaluates the skirt panel first (Evaluation is written back to skirt), keeps the
        /// bones in front of the resulting knee plane, then solves like UpdateCloth.
        /// </summary>
        public static void UpdateClothSkirt(
            NativeClothWorking[] workings, int count,
            NativeClothCollision[] collisions, ref NativeSkirtWorking skirt, in NativeSkirtArg arg,
            NativeRootParentWork[] rootParents,
            float stiffnessForceRate, float dragForceRate, float gravityRate,
            float windX, float windY, float windZ, float windStrength, bool collisionSwitch,
            float timescale, bool is60FPS, float moveRate, float addMoveRate, float springRate)
        {
            if (workings == null)
                return;

            count = Mathf.Min(count, workings.Length);
            ApplyKneePlane(workings, count, ref skirt, arg);

            SolveChain(workings, count, collisions, rootParents,
                stiffnessForceRate, dragForceRate, gravityRate, windX, windY, windZ, windStrength, collisionSwitch,
                timescale, is60FPS, moveRate, addMoveRate, springRate);
        }

        /// <summary>
        /// Raises skirt.Evaluation to the largest opening angle (degrees about RotationAxis)
        /// needed to keep the checked knees and ankles outside the panel. Callers reset Evaluation first
        /// (SkirtController uses -1).
        /// </summary>
        public static void UpdateSkirt(ref NativeSkirtWorking skirt, in NativeSkirtArg arg)
        {
            Vector3 root = arg.RootPos;
            Vector3 center = Relative(arg.CenterPos, root);

            // Order and radii: left knee, left ankle, right knee, right ankle.
            if (skirt.IsCheckLeftKnee != 0)
                EvaluateJoint(ref skirt, Relative(arg.KneeLPos, root), arg.KneeColliderRadius,
                    arg.InfluenceAngle, arg.InfluenceMaxAngle, center, root);

            if (skirt.IsCheckLeftAnkle != 0)
                EvaluateJoint(ref skirt, Relative(arg.AnkleLPos, root), arg.AnkleColliderRadius,
                    arg.InfluenceAngle, arg.InfluenceMaxAngle, center, root);

            if (skirt.IsCheckRightKnee != 0)
                EvaluateJoint(ref skirt, Relative(arg.KneeRPos, root), arg.KneeColliderRadius,
                    arg.InfluenceAngle, arg.InfluenceMaxAngle, center, root);

            if (skirt.IsCheckRightAnkle != 0)
                EvaluateJoint(ref skirt, Relative(arg.AnkleRPos, root), arg.AnkleColliderRadius,
                    arg.InfluenceAngle, arg.InfluenceMaxAngle, center, root);
        }

        // ------------------------------------------------------------------ cloth

        private static void SolveChain(
            NativeClothWorking[] workings, int count,
            NativeClothCollision[] collisions, NativeRootParentWork[] rootParents,
            float stiffnessForceRate, float dragForceRate, float gravityRate,
            float windX, float windY, float windZ, float windStrength, bool collisionSwitch,
            float timescale, bool is60FPS, float moveRate, float addMoveRate, float springRate)
        {
            if (count <= 0 || rootParents == null)
                return;

            for (int i = 0; i < count; i++)
            {
                ref NativeClothWorking w = ref workings[i];

                if (i == 0)
                {
                    // Bone 0 keeps the Self/Parent the caller wrote; its animation rotation becomes world space.
                    if ((uint)w.ParentWorkIndex >= (uint)rootParents.Length)
                        return;
                    w.AnimationRotation = Mul(rootParents[w.ParentWorkIndex].WorldRotation, w.AnimationRotation);
                }
                else
                {
                    ref NativeClothWorking parent = ref workings[i - 1];
                    w.SelfPosition = parent.TargetPosition;
                    w.ParentRotation = parent.FinalRotation;
                    w.AnimationRotation = Mul(parent.AnimationRotation, w.AnimationRotation);
                }

                SolveBone(ref w, collisions, rootParents,
                    stiffnessForceRate, dragForceRate, gravityRate, windX, windY, windZ, windStrength, collisionSwitch,
                    timescale, is60FPS, moveRate, addMoveRate, springRate);
            }
        }

        private static void SolveBone(
            ref NativeClothWorking w,
            NativeClothCollision[] collisions, NativeRootParentWork[] rootParents,
            float stiffnessForceRate, float dragForceRate, float gravityRate,
            float windX, float windY, float windZ, float windStrength, bool collisionSwitch,
            float timescale, bool is60FPS, float moveRate, float addMoveRate, float springRate)
        {
            if (w.IsSkip != 0)
                return;

            // Velocity is stored as previous - current, halved at 30 fps.
            float vx = w.PrevTargetPosition.x - w.TargetPosition.x;
            float vy = w.PrevTargetPosition.y - w.TargetPosition.y;
            float vz = w.PrevTargetPosition.z - w.TargetPosition.z;
            if (!is60FPS)
            {
                vx *= 0.5f;
                vy *= 0.5f;
                vz *= 0.5f;
            }
            w.PrevTargetPosition = w.TargetPosition;

            Quaternion rest = Mul(w.ParentRotation, w.InitLocalRotation);
            Vector3 aim = Rotate(rest, w.BoneAxis);
            w.AimVector = aim;

            float stiffness = ((stiffnessForceRate * w.StiffnessForce) / StiffnessDivisor) / FrameDivisor;
            float drag = ((dragForceRate * w.DragForce) / DragDivisor) / FrameDivisor;
            float horizontalWind = (w.HorizontalWindRateFast - w.HorizontalWindRateSlow) * windStrength + w.HorizontalWindRateSlow;
            float verticalWind = (w.VerticalWindRateFast - w.VerticalWindRateSlow) * windStrength + w.VerticalWindRateSlow;
            float gravity = ((gravityRate * w.Gravity) / GravityDivisor) / FrameDivisor;

            float fx = stiffness * aim.x + drag * vx + horizontalWind * windX + w.ConnectedForce.x / FrameDivisor;
            float fy = ((stiffness * aim.y + drag * vy) - gravity) + verticalWind * windY + w.ConnectedForce.y / FrameDivisor;
            float fz = stiffness * aim.z + drag * vz + horizontalWind * windZ + w.ConnectedForce.z / FrameDivisor;
            w.Force = new Vector3(fx, fy, fz);

            // Verlet step: the 60 fps path rounds the inertia part to float first.
            Vector3 target = w.TargetPosition;
            double step = timescale;
            float px, py, pz;
            if (is60FPS)
            {
                px = (float)((double)(target.x - vx * timescale) + (double)fx * ForceStep60 * step);
                py = (float)((double)(target.y - vy * timescale) + (double)fy * ForceStep60 * step);
                pz = (float)((double)(target.z - vz * timescale) + (double)fz * ForceStep60 * step);
            }
            else
            {
                px = (float)(((double)target.x - ((double)vx + (double)vx) * step) + (double)fx * ForceStep30 * step);
                py = (float)(((double)target.y - ((double)vy + (double)vy) * step) + (double)fy * ForceStep30 * step);
                pz = (float)(((double)target.z - ((double)vz + (double)vz) * step) + (double)fz * ForceStep30 * step);
            }

            // Pull toward the rest pose by hip movement (moveRate / addMoveRate) and the spring rate.
            float rate = w.IsAddSpring != 0 ? addMoveRate : moveRate;
            if (rate >= 0f)
                springRate = ((1f - w.MoveSpringApplyRate) * rate + w.MoveSpringApplyRate) * springRate;
            if (is60FPS)
                springRate = Mathf.Sqrt(springRate);

            Vector3 self = w.SelfPosition;
            float length = w.InitBoneDistance;
            if (1f > springRate)
            {
                float aimLength = Mathf.Sqrt(aim.y * aim.y + aim.x * aim.x + aim.z * aim.z);
                float rx = (aim.x / aimLength) * length + self.x;
                float ry = (aim.y / aimLength) * length + self.y;
                float rz = (aim.z / aimLength) * length + self.z;
                px = (px - rx) * springRate + rx;
                py = (py - ry) * springRate + ry;
                pz = (pz - rz) * springRate + rz;
            }

            // Back to bone length.
            {
                float dx = px - self.x;
                float dy = py - self.y;
                float dz = pz - self.z;
                float d = Mathf.Sqrt(dy * dy + dx * dx + dz * dz);
                px = (dx / d) * length + self.x;
                py = (dy / d) * length + self.y;
                pz = (dz / d) * length + self.z;
            }

            if (w.ActiveCollision > 0 && collisionSwitch)
                Collide(ref w, ref px, ref py, ref pz, collisions, rootParents);

            // Skirt knee plane (set by UpdateClothSkirt): keep the bone CollisionRadius in front of it.
            if (w.IsCheckSkirtKnee != 0)
            {
                Vector3 n = w.SkirtKneeNormal;
                Vector3 o = w.SkirtNormalPos;
                float h = (py - o.y) * n.y + (px - o.x) * n.x + (pz - o.z) * n.z;
                if (h < w.CollisionRadius)
                {
                    h = w.CollisionRadius - h;
                    float dx = (n.x * h + px) - self.x;
                    float dy = (h * n.y + py) - self.y;
                    float dz = (h * n.z + pz) - self.z;
                    float d = Mathf.Sqrt(dy * dy + dx * dx + dz * dz);
                    px = (dx / d) * length + self.x;
                    py = (dy / d) * length + self.y;
                    pz = (dz / d) * length + self.z;
                }
            }

            float ex = px - self.x;
            float ey = py - self.y;
            float ez = pz - self.z;
            float eLength = Mathf.Sqrt(ey * ey + ex * ex + ez * ez);
            ex /= eLength;
            ey /= eLength;
            ez /= eLength;
            w.Diff = new Vector3(ex, ey, ez);

            // Shortest rotation from aim to the new direction, applied on top of the rest pose.
            float k = aim.y * ey + aim.x * ex + aim.z * ez + 1f;
            k = k + k;
            float s = Mathf.Sqrt(k);
            var fromTo = new Quaternion(
                (aim.y * ez - aim.z * ey) / s,
                (aim.z * ex - aim.x * ez) / s,
                (aim.x * ey - aim.y * ex) / s,
                s * 0.5f);
            Quaternion final = Mul(fromTo, rest);

            if (w.IsLimit == 0)
            {
                w.FinalRotation = final;
                w.TargetPosition = new Vector3(px, py, pz);
            }
            else
            {
                final = ApplyLimit(ref w, final);
                w.FinalRotation = final;

                Vector3 v = Rotate(final, w.BoneAxis);
                float d = Mathf.Sqrt(v.y * v.y + v.x * v.x + v.z * v.z);
                w.TargetPosition = new Vector3(
                    (v.x / d) * length + self.x,
                    (v.y / d) * length + self.y,
                    (v.z / d) * length + self.z);
            }

            // Blend toward the animated rotation (normalized lerp on the shorter arc).
            float ratio = w.DynamicRatio;
            if (ratio < 1f)
            {
                Quaternion a = w.AnimationRotation;
                Quaternion f = w.FinalRotation;
                if (a.y * f.y + a.x * f.x + a.z * f.z + a.w * f.w < 0f)
                    f = new Quaternion(-f.x, -f.y, -f.z, -f.w);

                float qy = (f.y - a.y) * ratio + a.y;
                float qx = (f.x - a.x) * ratio + a.x;
                float qz = (f.z - a.z) * ratio + a.z;
                float qw = (f.w - a.w) * ratio + a.w;
                float q = Mathf.Sqrt(qy * qy + qx * qx + qz * qz + qw * qw);
                w.FinalRotation = new Quaternion(qx / q, qy / q, qz / q, qw / q);
            }
        }

        /// <summary>
        /// Clamps the rotation relative to the rest pose. Euler angles come from ToEuler, are wrapped to
        /// (-180, 180], and component i is clamped to [-LimitRotationMin[i], LimitRotationMax[i]].
        /// </summary>
        private static Quaternion ApplyLimit(ref NativeClothWorking w, Quaternion final)
        {
            Quaternion local = Mul(Conjugate(w.InitLocalRotation), Mul(Conjugate(w.ParentRotation), final));
            ToEuler(local, out float e0, out float e1, out float e2);

            e0 = WrapDegrees(e0);
            e1 = WrapDegrees(e1);
            e2 = WrapDegrees(e2);

            e0 = ClampLimit(e0, w.LimitRotationMin.x, w.LimitRotationMax.x);
            e1 = ClampLimit(e1, w.LimitRotationMin.y, w.LimitRotationMax.y);
            e2 = ClampLimit(e2, w.LimitRotationMin.z, w.LimitRotationMax.z);

            LimitHalfAngle(e2, out float s2, out float c2);
            LimitHalfAngle(e0, out float s0, out float c0);
            LimitHalfAngle(e1, out float s1, out float c1);

            float a = s1 * c0;
            float b = s1 * s0;
            float c = c1 * c0;
            float d = c1 * s0;
            var euler = new Quaternion(
                d * c2 + a * s2,
                a * c2 - d * s2,
                c * s2 - b * c2,
                c * c2 + b * s2);

            return Mul(w.ParentRotation, Mul(w.InitLocalRotation, euler));
        }

        private static float WrapDegrees(float degrees)
        {
            float wrapped = (float)(((double)degrees + 360.0) % 360.0);
            if (wrapped > 180f)
                wrapped = (float)((double)wrapped - 360.0);
            return wrapped;
        }

        private static float ClampLimit(float value, float min, float max)
        {
            float low = -min;
            if (low > value)
                return low;
            return max < value ? max : value;
        }

        private static void LimitHalfAngle(float degrees, out float sin, out float cos)
        {
            float half = (float)((((double)(degrees + degrees) * Pi) / 360.0) * 0.5);
            sin = Mathf.Sin(half);
            cos = Mathf.Cos(half);
        }

        /// <summary>Quaternion to Euler angles (degrees). e0 comes from asin, e1 and e2 from atan2.</summary>
        private static void ToEuler(Quaternion q, out float e0, out float e1, out float e2)
        {
            float x = q.x, y = q.y, z = q.z, w = q.w;

            double zz2 = z * z; zz2 += zz2;
            double yy2 = y * y; yy2 += yy2;
            double wx2 = w * x; wx2 += wx2;
            float m00 = (float)((1.0 - yy2) - zz2);
            double wz2 = w * z; wz2 += wz2;
            double xy2 = y * x; xy2 += xy2;
            float m01 = (float)(xy2 - wz2);
            double zy2 = z * y; zy2 += zy2;
            float s = (float)(zy2 - wx2);

            float r0, r1, r2;
            if (Epsilon > Mathf.Abs(1f - s))
            {
                r0 = HalfPi;
                r1 = 0f;
                r2 = Mathf.Atan2(m01, m00);
            }
            else if (Epsilon > Mathf.Abs(-1f - s))
            {
                r0 = -HalfPi;
                r1 = 0f;
                r2 = Mathf.Atan2(m01, m00);
            }
            else
            {
                double xx2 = x * x; xx2 += xx2;
                double oneMinusXX = 1.0 - xx2;
                r0 = Mathf.Asin(Mathf.Clamp(-s, -1f, 1f));
                double wy2 = w * y; wy2 += wy2;
                double zx2 = z * x; zx2 += zx2;
                r1 = Mathf.Atan2((float)(wy2 + zx2), (float)(oneMinusXX - yy2));
                r2 = Mathf.Atan2((float)(xy2 + wz2), (float)(oneMinusXX - zz2));
            }

            e0 = (float)((double)(r0 * 360f) / TwoPi);
            e1 = (float)((double)(r1 * 360f) / TwoPi);
            e2 = (float)((double)(r2 * 360f) / TwoPi);
        }

        /// <summary>
        /// Pushes the bone tip out of (IsInner: back into) the bone's colliders, in CIndex slot order.
        /// Type 0 sphere, 2 capsule, 3 plane; other types are ignored. Positions are local to
        /// rootParents[ParentWorkIndex]; plane Normal/Distance are used as given.
        /// </summary>
        private static void Collide(ref NativeClothWorking w, ref float px, ref float py, ref float pz,
            NativeClothCollision[] collisions, NativeRootParentWork[] rootParents)
        {
            if (collisions == null)
                return;

            Vector3 self = w.SelfPosition;
            float length = w.InitBoneDistance;
            int active = Mathf.Min(w.ActiveCollision, MaxCollisionSlots);

            for (int slot = 0; slot < active; slot++)
            {
                int index = GetCollisionIndex(ref w, slot);
                if ((uint)index >= (uint)collisions.Length)
                    continue;

                ref NativeClothCollision c = ref collisions[index];
                if (c.IsEnable == 0)
                    continue;
                if (w.CheckCharaCollision == 0 && c.IsCharaCollision != 0)
                    continue;

                if (c.Type == 3)
                {
                    float d = (py * c.Normal.y + c.Normal.x * px + pz * c.Normal.z) - c.Distance;
                    if (!(d > w.CollisionRadius))
                    {
                        d = w.CollisionRadius - d;
                        px = c.Normal.x * d + px;
                        py = d * c.Normal.y + py;
                        pz = d * c.Normal.z + pz;
                        float dx = px - self.x, dy = py - self.y, dz = pz - self.z;
                        float l = Mathf.Sqrt(dx * dx + dy * dy + dz * dz);
                        px = (dx / l) * length + self.x;
                        py = (dy / l) * length + self.y;
                        pz = (dz / l) * length + self.z;
                    }
                    continue;
                }

                if (c.Type != 0 && c.Type != 2)
                    continue;
                if (rootParents == null || (uint)c.ParentWorkIndex >= (uint)rootParents.Length)
                    continue;

                Quaternion rotation = rootParents[c.ParentWorkIndex].WorldRotation;
                Vector3 origin = rootParents[c.ParentWorkIndex].WorldPosition;
                Vector3 ra = Rotate(rotation, c.Position);
                float ax = ra.x + origin.x;
                float ay = ra.y + origin.y;
                float az = ra.z + origin.z;

                if (c.Type == 0)
                {
                    float dx = px - ax, dy = py - ay, dz = pz - az;
                    float dSq = dy * dy + dx * dx + dz * dz;
                    if (c.IsInner == 0)
                    {
                        float r = c.Radius + w.CollisionRadius;
                        if (dSq <= r * r)
                        {
                            float d = Mathf.Sqrt(dSq);
                            px = (dx / d) * r + ax;
                            py = (dy / d) * r + ay;
                            pz = (dz / d) * r + az;
                            float sx = px - self.x, sy = py - self.y, sz = pz - self.z;
                            float l = Mathf.Sqrt(sx * sx + sy * sy + sz * sz);
                            px = (sx / l) * length + self.x;
                            py = (sy / l) * length + self.y;
                            pz = (sz / l) * length + self.z;
                        }
                    }
                    else
                    {
                        float r = c.Radius - w.CollisionRadius;
                        if (r * r <= dSq)
                        {
                            float d = Mathf.Sqrt(dSq);
                            py = (dy / d) * r + ay;
                            px = (dx / d) * r + ax;
                            pz = (dz / d) * r + az;
                            float sx = px - self.x, sy = py - self.y, sz = pz - self.z;
                            float l = Mathf.Sqrt(sy * sy + sx * sx + sz * sz);
                            px = (sx / l) * length + self.x;
                            py = (sy / l) * length + self.y;
                            pz = (sz / l) * length + self.z;
                        }
                    }
                    continue;
                }

                // Capsule (IsInner is ignored).
                Vector3 rb = Rotate(rotation, c.Position2);
                float bx = rb.x + origin.x;
                float by = rb.y + origin.y;
                float bz = rb.z + origin.z;
                float radius = c.Radius + w.CollisionRadius;

                float abx = bx - ax, aby = by - ay, abz = bz - az;
                float abLength = Mathf.Sqrt(abx * abx + aby * aby + abz * abz);
                float apx = px - ax, apy = py - ay, apz = pz - az;
                float t = apy * (aby / abLength) + apx * (abx / abLength) + apz * (abz / abLength);

                if (0f <= t && t < abLength)
                {
                    float qx = t * (abx / abLength);
                    float qy = t * (aby / abLength);
                    float qz = t * (abz / abLength);
                    float ox = apx - qx, oy = apy - qy, oz = apz - qz;
                    float d = Mathf.Sqrt(oy * oy + ox * ox + oz * oz);
                    if (d < radius)
                    {
                        float scale = radius / d;
                        px = qx + ax + ox * scale;
                        py = qy + ay + oy * scale;
                        pz = qz + az + oz * scale;
                        float sx = px - self.x, sy = py - self.y, sz = pz - self.z;
                        float l = Mathf.Sqrt(sy * sy + sx * sx + sz * sz);
                        px = (sx / l) * length + self.x;
                        py = (sy / l) * length + self.y;
                        pz = (sz / l) * length + self.z;
                        continue;
                    }
                }

                // Beyond the segment: push off the end caps. These pushes are not put back at bone length.
                float apSq = apy * apy + apx * apx + apz * apz;
                if (radius * radius < apSq)
                {
                    float bpy = py - by, bpx = px - bx, bpz = pz - bz;
                    float bpSq = bpx * bpx + bpy * bpy + bpz * bpz;
                    if (bpSq <= radius * radius)
                    {
                        float d = Mathf.Sqrt(bpSq);
                        px = (bpx / d) * radius + bx;
                        py = (bpy / d) * radius + by;
                        pz = (bpz / d) * radius + bz;
                    }
                }
                else
                {
                    float d = Mathf.Sqrt(apSq);
                    px = (apx / d) * radius + ax;
                    py = (apy / d) * radius + ay;
                    pz = (apz / d) * radius + az;
                }
            }
        }

        private static int GetCollisionIndex(ref NativeClothWorking w, int slot)
        {
            switch (slot)
            {
                case 0: return w.CIndex0;
                case 1: return w.CIndex1;
                case 2: return w.CIndex2;
                case 3: return w.CIndex3;
                case 4: return w.CIndex4;
                case 5: return w.CIndex5;
                case 6: return w.CIndex6;
                case 7: return w.CIndex7;
                case 8: return w.CIndex8;
                case 9: return w.CIndex9;
                case 10: return w.CIndex10;
                case 11: return w.CIndex11;
                case 12: return w.CIndex12;
                case 13: return w.CIndex13;
                case 14: return w.CIndex14;
                case 15: return w.CIndex15;
                default: return -1;
            }
        }

        // ------------------------------------------------------------------ skirt

        /// <summary>
        /// The skirt part of UpdateClothSkirt: clears IsCheckSkirtKnee, sets Evaluation to -360 and runs
        /// UpdateSkirt. If any joint produced a value, every bone gets the knee plane: SkirtInitNormal rotated
        /// about RotationAxis by Evaluation - OffsetAngle, through SkirtRootPos (relative to arg.RootPos).
        /// </summary>
        private static void ApplyKneePlane(NativeClothWorking[] workings, int count,
            ref NativeSkirtWorking skirt, in NativeSkirtArg arg)
        {
            for (int i = 0; i < count; i++)
                workings[i].IsCheckSkirtKnee = 0;

            if (count <= 0)
                return;

            skirt.Evaluation = NoEvaluation;
            UpdateSkirt(ref skirt, arg);
            if (!(skirt.Evaluation > NoEvaluation))
                return;

            Quaternion q = AxisAngle(skirt.RotationAxis, skirt.Evaluation - skirt.OffsetAngle);
            Vector3 normal = Rotate(q, skirt.SkirtInitNormal);
            Vector3 pos = Relative(skirt.SkirtRootPos, arg.RootPos);

            for (int i = 0; i < count; i++)
            {
                workings[i].SkirtKneeNormal = normal;
                workings[i].SkirtNormalPos = pos;
                workings[i].IsCheckSkirtKnee = 1;
            }
        }

        /// <summary>
        /// joint and center are relative to root. Evaluation = max(Evaluation, angle),
        /// where angle opens the panel until the joint sphere is tangent to it, weighted down between
        /// InfluenceAngle and InfluenceMaxAngle. Joints behind the panel give a negative angle.
        /// </summary>
        private static void EvaluateJoint(ref NativeSkirtWorking w, Vector3 joint, float radius,
            float influenceAngle, float influenceMaxAngle, Vector3 center, Vector3 root)
        {
            Vector3 n = w.SkirtInitNormal;
            Vector3 a = w.RotationAxis;

            // Skirt root and initial child, relative to root.
            float rx = w.SkirtRootPos.x - root.x;
            float ry = w.SkirtRootPos.y - root.y;
            float rz = w.SkirtRootPos.z - root.z;
            float cx = w.SkirtInitChildPos.x - root.x;
            float cy = w.SkirtInitChildPos.y - root.y;
            float cz = w.SkirtInitChildPos.z - root.z;

            // Joint from the skirt root.
            float dx = joint.x - rx;
            float dy = joint.y - ry;
            float dz = joint.z - rz;

            // Signed distance of the sphere's far side from the initial panel plane.
            float height = (joint.y - cy) * n.y + (joint.x - cx) * n.x + (joint.z - cz) * n.z + radius;

            float distSq = dy * dy + dx * dx + dz * dz;
            float dist = Mathf.Sqrt(distSq);
            float tangent = Mathf.Sqrt(distSq - radius * radius);
            float along = (tangent / dist) * tangent;   // tangent point, component along d
            float side = (radius / dist) * tangent;     // tangent point, component along axis x d

            float ex = a.y * dz - a.z * dy;
            float ey = a.z * dx - a.x * dz;
            float ez = a.x * dy - a.y * dx;
            float eLen = Mathf.Sqrt(ey * ey + ex * ex + ez * ez);

            // Initial panel direction (skirt root -> child), normalized.
            float sx = cx - rx;
            float sy = cy - ry;
            float sz = cz - rz;
            float sLen = Mathf.Sqrt(sy * sy + sx * sx + sz * sz);
            float ny = sy / sLen;
            float nz = sz / sLen;
            float nx = sx / sLen;
            float nLenSq = ny * ny + nx * nx + nz * nz;

            float proj = ((dy / dist) * along + (ey / eLen) * side) * ny
                       + ((dx / dist) * along + (ex / eLen) * side) * nx
                       + ((dz / dist) * along + (ez / eLen) * side) * nz;

            float nLen = Mathf.Sqrt(nLenSq);
            float angle;
            if (Epsilon > nLen)
            {
                angle = 0f;
            }
            else
            {
                float vx = (proj * nx + rx + height * n.x) - rx;
                float vy = (proj * ny + ry + height * n.y) - ry;
                float vz = (proj * nz + rz + height * n.z) - rz;
                float vLen = Mathf.Sqrt(vy * vy + vx * vx + vz * vz);
                if (Epsilon > vLen)
                {
                    angle = 0f;
                }
                else
                {
                    float cos = ((vy * ny + vx * nx + vz * nz) / nLen) / vLen;
                    // System.Math: acos must stay in double here; Mathf.Acos would round it to float first.
                    angle = (float)((System.Math.Acos(cos) * FullTurnDegrees) / TwoPi);
                }
            }

            if (0f > height)
            {
                angle = angle * -1f;
            }
            else
            {
                // Rotate the panel by angle and measure how far the joint is from it, seen from center.
                Vector3 t = Rotate(AxisAngle(a, angle), new Vector3(sx, sy, sz));

                float jx = joint.x - center.x;
                float jy = joint.y - center.y;
                float jz = joint.z - center.z;
                float jLen = Mathf.Sqrt(jy * jy + jx * jx + jz * jz);

                float px = (t.x + rx) - center.x;
                float py = (t.y + ry) - center.y;
                float pz = (t.z + rz) - center.z;
                float pLen = Mathf.Sqrt(py * py + px * px + pz * pz);

                float cosInfluence = (py / pLen) * (jy / jLen) + (px / pLen) * (jx / jLen) + (pz / pLen) * (jz / jLen);
                // System.Math: acos stays in double until after the degree conversion.
                float influence = (float)(System.Math.Acos(cosInfluence) * Rad2Deg);

                if (influence > influenceMaxAngle)
                {
                    if (0f > w.Evaluation)
                        w.Evaluation = 0f;
                    return;
                }

                float weight = influence > influenceAngle
                    ? 1f - (influence - influenceAngle) / (influenceMaxAngle - influenceAngle)
                    : 1f;
                angle = angle * weight;
            }

            if (angle > w.Evaluation)
                w.Evaluation = angle;
        }

        /// <summary>Axis-angle quaternion: half angle rounded to float, sin/cos in double, axis not normalized.</summary>
        private static Quaternion AxisAngle(Vector3 axis, float degrees)
        {
            float half = (float)((double)degrees * Deg2Rad * 0.5);
            // System.Math: the axis is multiplied by the double sine; Mathf.Sin would round it to float first.
            double s = System.Math.Sin(half);
            return new Quaternion(
                (float)((double)axis.x * s),
                (float)((double)axis.y * s),
                (float)((double)axis.z * s),
                Mathf.Cos(half));
        }

        // ------------------------------------------------------------------ math

        /// <summary>a * b. The operand order is deliberate (it affects rounding).</summary>
        private static Quaternion Mul(Quaternion a, Quaternion b)
        {
            return new Quaternion(
                (a.w * b.x + a.x * b.w) + a.y * b.z - a.z * b.y,
                (a.w * b.y + a.y * b.w) + a.z * b.x - a.x * b.z,
                (a.w * b.z + a.z * b.w) + a.x * b.y - a.y * b.x,
                (a.w * b.w - a.x * b.x) - a.y * b.y - a.z * b.z);
        }

        private static Quaternion Conjugate(Quaternion q)
        {
            return new Quaternion(-q.x, -q.y, -q.z, q.w);
        }

        /// <summary>q * (v, 0) * conj(q). q is not assumed to be normalized.</summary>
        private static Vector3 Rotate(Quaternion q, Vector3 v)
        {
            Quaternion t = Mul(q, new Quaternion(v.x, v.y, v.z, 0f));
            Quaternion r = Mul(t, Conjugate(q));
            return new Vector3(r.x, r.y, r.z);
        }

        private static Vector3 Relative(Vector3 p, Vector3 root)
        {
            return new Vector3(p.x - root.x, p.y - root.y, p.z - root.z);
        }
    }
}
