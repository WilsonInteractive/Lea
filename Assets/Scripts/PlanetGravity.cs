using UnityEngine;

// Round planet: up points straight away from the centre.
// Put this on the planet (its pivot should be the planet's centre, or set Center).
public class PlanetGravity : GravitySource
{
    [Tooltip("Centre of the planet, relative to this object.")]
    public Vector3 center;

    [Tooltip("Radius of the planet's surface in world units. Only used to decide which of two overlapping planets is nearer, and for the gizmo.")]
    [Min(0f)] public float radius = 10f;

    [Tooltip("How far above the surface the pull reaches, in world units. 0 = unlimited.")]
    [Min(0f)] public float range = 0f;

    [Tooltip("Pull outwards instead, for walking on the inside of a hollow planet.")]
    public bool inverted;

    public Vector3 WorldCenter => transform.TransformPoint(center);

    public override bool Sample(Vector3 position, out Vector3 up, out float distance)
    {
        Vector3 offset = position - WorldCenter;
        float fromCenter = offset.magnitude;

        distance = inverted ? radius - fromCenter : fromCenter - radius;
        if (range > 0f && distance > range)
        {
            up = Vector3.zero;
            return false;
        }

        up = fromCenter > 0.0001f ? offset / fromCenter : transform.up;
        if (inverted)
            up = -up;
        return true;
    }

    // Guess the radius from whatever is rendered under this object when the component is first added.
    void Reset()
    {
        Renderer[] renderers = GetComponentsInChildren<Renderer>();
        if (renderers.Length == 0)
            return;

        Bounds bounds = renderers[0].bounds;
        for (int i = 1; i < renderers.Length; i++)
            bounds.Encapsulate(renderers[i].bounds);

        Vector3 extents = bounds.extents;
        radius = Mathf.Max(extents.x, Mathf.Max(extents.y, extents.z));
    }

    void OnDrawGizmosSelected()
    {
        Gizmos.color = new Color(0.3f, 0.8f, 1f, 0.9f);
        Gizmos.DrawWireSphere(WorldCenter, radius);
        if (range > 0f)
        {
            Gizmos.color = new Color(0.3f, 0.8f, 1f, 0.35f);
            Gizmos.DrawWireSphere(WorldCenter, radius + range);
        }
    }
}
