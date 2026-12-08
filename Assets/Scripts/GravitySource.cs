using System.Collections.Generic;
using UnityEngine;

// Base class for a gravity field: something that answers "which way is up at this position?".
// Put one of the ready-made fields on a planet:
//   PlanetGravity      - round planets (up points away from the centre)
//   BoxGravity         - cube planets (up points away from the nearest face, rounded at edges)
//   DirectionalGravity - flat areas (up is the same everywhere inside a box-shaped zone)
// Where fields overlap, the highest Priority wins. Equal priorities go to whichever surface is nearer.
public abstract class GravitySource : MonoBehaviour
{
    [Tooltip("Where fields overlap, the highest priority wins. Give a zone on top of a planet a higher number than the planet.")]
    public int priority;

    [Tooltip("Multiplies the character's gravity while this field is in charge. 0.5 = floaty moon, 2 = heavy.")]
    [Min(0f)] public float gravityScale = 1f;

    static readonly List<GravitySource> s_Active = new List<GravitySource>();

    protected virtual void OnEnable()
    {
        if (!s_Active.Contains(this))
            s_Active.Add(this);
    }

    protected virtual void OnDisable()
    {
        s_Active.Remove(this);
    }

    // Keeps the list clean when "Enter Play Mode Options" skips the domain reload.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetList()
    {
        s_Active.Clear();
    }

    // Which way is up at this position? Returns false when the position is outside this field.
    // "distance" is how far the position is from the field's surface (negative = inside the shape).
    public abstract bool Sample(Vector3 position, out Vector3 up, out float distance);

    // The field in charge at a position, or null in empty space.
    public static GravitySource Find(Vector3 position, out Vector3 up)
    {
        GravitySource best = null;
        float bestDistance = 0f;
        up = Vector3.zero;

        for (int i = 0; i < s_Active.Count; i++)
        {
            GravitySource source = s_Active[i];
            if (!source.Sample(position, out Vector3 sourceUp, out float distance))
                continue;

            bool wins = best == null
                || source.priority > best.priority
                || (source.priority == best.priority && distance < bestDistance);

            if (wins)
            {
                best = source;
                bestDistance = distance;
                up = sourceUp;
            }
        }

        return best;
    }
}
