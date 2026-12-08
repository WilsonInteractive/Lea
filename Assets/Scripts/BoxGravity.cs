using UnityEngine;

// Cube planet: above a face, up is that face's normal. Around edges and corners it blends smoothly,
// so a character can run over an edge onto the next face.
// Size works like a BoxCollider's: it is scaled by the object's transform (a default Cube needs 1, 1, 1).
public class BoxGravity : GravitySource
{
    [Tooltip("Centre of the box, relative to this object.")]
    public Vector3 center;

    [Tooltip("Size of the box, scaled by this object's transform just like a BoxCollider.")]
    public Vector3 size = Vector3.one;

    [Tooltip("How far from the faces the pull reaches, in world units. 0 = unlimited.")]
    [Min(0f)] public float range = 0f;

    public override bool Sample(Vector3 position, out Vector3 up, out float distance)
    {
        Quaternion rotation = transform.rotation;
        Vector3 half = HalfExtents();

        // Position in the box's own axes, in world units (so squashed boxes still behave).
        Vector3 local = Quaternion.Inverse(rotation) * (position - transform.TransformPoint(center));
        Vector3 nearest = new Vector3(
            Mathf.Clamp(local.x, -half.x, half.x),
            Mathf.Clamp(local.y, -half.y, half.y),
            Mathf.Clamp(local.z, -half.z, half.z));

        Vector3 outside = local - nearest;
        float outsideDistance = outside.magnitude;
        Vector3 localUp;

        if (outsideDistance > 0.0001f)
        {
            // Outside: up points away from the nearest point on the box.
            localUp = outside / outsideDistance;
            distance = outsideDistance;
        }
        else
        {
            // Inside the box (shouldn't normally happen): push out through the nearest face.
            float dx = half.x - Mathf.Abs(local.x);
            float dy = half.y - Mathf.Abs(local.y);
            float dz = half.z - Mathf.Abs(local.z);

            if (dx <= dy && dx <= dz)
            {
                localUp = new Vector3(Mathf.Sign(local.x), 0f, 0f);
                distance = -dx;
            }
            else if (dy <= dz)
            {
                localUp = new Vector3(0f, Mathf.Sign(local.y), 0f);
                distance = -dy;
            }
            else
            {
                localUp = new Vector3(0f, 0f, Mathf.Sign(local.z));
                distance = -dz;
            }
        }

        if (range > 0f && distance > range)
        {
            up = Vector3.zero;
            return false;
        }

        up = rotation * localUp;
        return true;
    }

    Vector3 HalfExtents()
    {
        Vector3 scale = transform.lossyScale;
        return new Vector3(
            Mathf.Abs(size.x * scale.x),
            Mathf.Abs(size.y * scale.y),
            Mathf.Abs(size.z * scale.z)) * 0.5f;
    }

    void OnDrawGizmosSelected()
    {
        Vector3 half = HalfExtents();
        Gizmos.matrix = Matrix4x4.TRS(transform.TransformPoint(center), transform.rotation, Vector3.one);
        Gizmos.color = new Color(0.3f, 0.8f, 1f, 0.9f);
        Gizmos.DrawWireCube(Vector3.zero, half * 2f);
        if (range > 0f)
        {
            Gizmos.color = new Color(0.3f, 0.8f, 1f, 0.35f);
            Gizmos.DrawWireCube(Vector3.zero, (half + Vector3.one * range) * 2f);
        }
    }
}
