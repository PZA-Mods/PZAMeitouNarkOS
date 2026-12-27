// PZA's NarkOS: Real 3D FLIR Thermal signature projection for Drone Feed / CCTV (game-free Core).
// Author: PZA. Licence: GPLv3 or later.
// Projects live 3D world heat emitters (living organics, cool Skeletons with warm CPU cores, vehicles, fires, blasts)
// into camera-UV slots packed into the unused uPic[0..95] uniform array during CCTV/Drone mode (zero extra UBO bytes!).
using System.Numerics;

namespace PZA.NarkOS.Core;

/// <summary>
/// One 3D world-space heat signature for real FLIR thermal imaging.
/// Kind: 0 = warm organic humanoid capsule, 1 = Skeleton (cool metal + warm chest CPU core),
/// 2 = prone/animal organic body, 3 = hot engine/vehicle/fire/explosion bloom.
/// </summary>
public readonly record struct ThermalEmitter(Vector3 WorldPos, float Radius, float Height, float Temp, int Kind);

public static class ThermalFlir
{
    public const int MaxSlots = 48;
    public const float MaxRangeUnits = 3200f; // 320 m max thermal lock range (10 units = 1 m)

    /// <summary>
    /// Project up to MaxSlots nearest visible 3D heat emitters into camera UV space (0..1) matching CrtShader's camUv.
    /// Packs slot i into dst[i] = (camUv.x, camUv.y, radU, radV) and dst[MaxSlots + i] = (temp, shape, distNorm, coreOnly).
    /// Returns the number of active slots written (0..MaxSlots).
    /// </summary>
    public static int Project(
        IReadOnlyList<ThermalEmitter> emitters,
        Vector3 eye,
        Matrix4x4 view,
        float fovRad,
        float aspect,
        bool topDown,
        Span<Vector4> dst)
    {
        if (emitters is null || emitters.Count == 0 || dst.Length < MaxSlots * 2) return 0;
        if (!float.IsFinite(fovRad) || fovRad <= 0.05f || fovRad >= 3.0f) return 0;
        if (!float.IsFinite(aspect) || aspect <= 0.1f || aspect >= 10f) return 0;

        float tanHalf = MathF.Tan(fovRad * 0.5f);
        if (!float.IsFinite(tanHalf) || tanHalf <= 1e-4f) return 0;

        // Collect nearest visible candidates first (so nearby bodies never get evicted by distant ones)
        Span<(float Dist, Vector4 A, Vector4 B)> hits = stackalloc (float, Vector4, Vector4)[MaxSlots];
        int count = 0;

        for (int i = 0; i < emitters.Count; i++)
        {
            var e = emitters[i];
            if (!float.IsFinite(e.WorldPos.X) || !float.IsFinite(e.WorldPos.Y) || !float.IsFinite(e.WorldPos.Z)) continue;
            if (!float.IsFinite(e.Temp) || e.Temp <= 0.02f) continue;

            Vector3 rel = e.WorldPos - eye;
            float distSq = rel.LengthSquared();
            if (distSq < 1f || distSq > MaxRangeUnits * MaxRangeUnits) continue;

            Vector3 vs = Vector3.TransformNormal(rel, view);
            // Meitou / OpenGL right-handed view space: forward is -Z
            float depth = -vs.Z;
            if (!float.IsFinite(depth) || depth <= 2f) continue;

            float ndcX = vs.X / (depth * tanHalf * aspect);
            float ndcY = vs.Y / (depth * tanHalf);
            if (MathF.Abs(ndcX) > 1.25f || MathF.Abs(ndcY) > 1.25f) continue;

            float u = ndcX * 0.5f + 0.5f;
            float v = topDown ? (0.5f - ndcY * 0.5f) : (ndcY * 0.5f + 0.5f);

            float rad = Math.Clamp(float.IsFinite(e.Radius) ? e.Radius : 6f, 2f, 220f);
            float hgt = Math.Clamp(float.IsFinite(e.Height) ? e.Height : rad * 2f, 2f, 240f);
            float radV = Math.Clamp((hgt * 0.5f) / (depth * tanHalf) * 0.5f, 0.004f, 0.28f);
            float radU = Math.Clamp(rad / (depth * tanHalf * aspect) * 0.5f, 0.003f, 0.28f);

            float temp = Math.Clamp(e.Temp, 0.05f, 2.5f);
            float shape = e.Kind is 0 or 1 ? 1f : 0f;    // 1 = tall humanoid capsule, 0 = round body/engine/blast
            float coreOnly = e.Kind == 1 ? 1f : 0f;      // 1 = Skeleton (cool shell + warm chest CPU core)
            float distNorm = Math.Clamp(depth / MaxRangeUnits, 0f, 1f);

            var a = new Vector4(u, v, radU, radV);
            var b = new Vector4(temp, shape, distNorm, coreOnly);

            if (count < MaxSlots)
            {
                hits[count++] = (depth, a, b);
            }
            else
            {
                // Replace farthest slot if this emitter is closer
                int farIdx = 0;
                float farD = hits[0].Dist;
                for (int k = 1; k < MaxSlots; k++)
                    if (hits[k].Dist > farD) { farD = hits[k].Dist; farIdx = k; }
                if (depth < farD) hits[farIdx] = (depth, a, b);
            }
        }

        for (int i = 0; i < count; i++)
        {
            dst[i] = hits[i].A;
            dst[MaxSlots + i] = hits[i].B;
        }
        return count;
    }
}
