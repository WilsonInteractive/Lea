using UnityEngine;

// Flat gravity: up is this object's green (Y) arrow everywhere inside a box-shaped zone.
// Use it for flat platforms, plateaus and rooms. Size works like a BoxCollider's (scaled by the transform).
public class DirectionalGravity : GravitySource
{
    [Tooltip("Centre of the zone, relative to this object.")]
    public Vector3 center;

    [Tooltip("Size of the zone, scaled by this object's transform just like a BoxCollider.")]
    public Vector3 size = new Vector3(10f, 10f, 10f);

    [Tooltip("Ignore the zone and apply everywhere. Handy as a low-priority fallback for a whole level.")]
    public bool everywhere;

    public override bool Sample(Vector3 position, out Vector3 up, out float distance)
    {
        up = transform.up;
        distance = 0f;
        if (everywhere)
            return true;

        Vector3 half = HalfExtents();
        Vector3 local = Quaternion.Inverse(transform.rotation) * (position - transform.TransformPoint(center));

        return Mathf.Abs(local.x) <= half.x
            && Mathf.Abs(local.y) <= half.y
            && Mathf.Abs(local.z) <= half.z;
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
        Vector3 worldCenter = transform.TransformPoint(center);
        Gizmos.color = new Color(0.3f, 0.8f, 1f, 0.9f);
        Gizmos.DrawLine(worldCenter, worldCenter + transform.up * 2f);

        if (everywhere)
            return;

        Gizmos.matrix = Matrix4x4.TRS(worldCenter, transform.rotation, Vector3.one);
        Gizmos.DrawWireCube(Vector3.zero, HalfExtents() * 2f);
    }
}
