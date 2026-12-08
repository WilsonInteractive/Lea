using UnityEngine;

// Put this on a planet (any object with a sphere-ish collider).
// It only answers one question: "which way is up at this position?"
public class PlanetGravity : MonoBehaviour
{
    public float gravity = 20f;

    public Vector3 GetUp(Vector3 position)
    {
        return (position - transform.position).normalized;
    }
}
