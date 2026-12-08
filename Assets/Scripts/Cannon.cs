using System.Collections;
using UnityEngine;
using UnityEngine.Events;

// Walk into the cannon and get fired along an arc to a landing spot, usually on another planet
// (like a launch star). The flight follows a fixed path, so gravity, planets and anything else in
// between can't throw it off course, and you always land on the spot.
//
// Setup:
//   1. Put this on the cannon. It needs a trigger collider; one is added when you add the component.
//   2. Drag what you want to land on into Target:
//      - a planet (anything with a collider): you land on its surface, on the side facing the cannon,
//        standing upright on it there;
//      - or an empty GameObject for an exact spot: you land right on it, standing along its green (Y) arrow.
//   3. Optional: an empty child as Muzzle, for where the player sits and which way they shoot out.
// The yellow line in the Scene view shows the flight path.
public class Cannon : MonoBehaviour
{
    [Tooltip("What to land on. A planet (or anything with a collider): land on its surface facing the cannon.\nAn empty GameObject: land exactly on it, standing along its green (Y) arrow.")]
    public Transform target;

    [Tooltip("Where the player's feet sit before firing. Its green (Y) arrow is the direction they shoot out. Uses this object when left empty.")]
    public Transform muzzle;

    [Tooltip("How far the path rises out of the muzzle and drops into the landing spot. Bigger = higher arc.")]
    [Min(0f)] public float arcHeight = 15f;

    [Tooltip("Seconds in the air.")]
    [Min(0.1f)] public float flightTime = 2f;

    [Tooltip("The flight slows down towards the end and touches down at this speed, in units per second. Lower = gentler landing.")]
    [Min(0f)] public float landingSpeed = 3f;

    [Tooltip("Seconds the player is pulled into the cannon before it fires.")]
    [Min(0f)] public float chargeTime = 0.4f;

    [Tooltip("Seconds after landing before this cannon can fire again.")]
    [Min(0f)] public float cooldown = 1f;

    [Tooltip("Runs when the cannon fires (sound, smoke, camera shake).")]
    public UnityEvent onFire = new UnityEvent();

    [Tooltip("Runs when the player lands.")]
    public UnityEvent onLand = new UnityEvent();

    GravityCharacterController _passenger;
    GravityCharacterController _landing;   // handed back, waiting to touch down
    Rigidbody _body;
    float _readyTime;
    Vector3 _landPoint;   // where the feet touch down
    Vector3 _landUp;      // the way the player stands there

    Transform Muzzle => muzzle != null ? muzzle : transform;

    void Reset()
    {
        if (GetComponent<Collider>() == null)
        {
            SphereCollider trigger = gameObject.AddComponent<SphereCollider>();
            trigger.radius = 1.5f;
            trigger.isTrigger = true;
        }
    }

    void OnTriggerEnter(Collider other)
    {
        if (_passenger != null || target == null || Time.time < _readyTime)
            return;

        // Ignore a player who is already flying (their controller is switched off until they land).
        GravityCharacterController player = other.GetComponentInParent<GravityCharacterController>();
        if (player != null && player.isActiveAndEnabled)
            StartCoroutine(Fire(player));
    }

    IEnumerator Fire(GravityCharacterController player)
    {
        // The controller is switched off for the flight and the body is moved along the path by hand.
        _passenger = player;
        _body = player.GetComponent<Rigidbody>();
        player.enabled = false;
        _body.linearVelocity = Vector3.zero;
        _body.angularVelocity = Vector3.zero;
        _body.isKinematic = true;

        UpdateLanding();
        Vector3 feetLocal = FeetLocal(player);
        Transform from = Muzzle;
        Vector3 start = from.position;
        Vector3 end = PathPoint(1f);

        // Face towards the landing spot.
        Vector3 forward = Vector3.ProjectOnPlane(end - start, from.up);
        if (forward.sqrMagnitude < 0.0001f)
            forward = Vector3.ProjectOnPlane(_body.rotation * Vector3.forward, from.up);
        Quaternion seated = Quaternion.LookRotation(forward.normalized, from.up);

        // 1. Get pulled into the cannon.
        Vector3 feet = _body.position + _body.rotation * feetLocal;
        Quaternion rotation = _body.rotation;
        for (float t = 0f; t < 1f;)
        {
            t = chargeTime > 0f ? Mathf.Min(t + Time.fixedDeltaTime / chargeTime, 1f) : 1f;
            float s = Mathf.SmoothStep(0f, 1f, t);
            Place(Vector3.Lerp(feet, start, s), Quaternion.Slerp(rotation, seated, s), feetLocal);
            yield return new WaitForFixedUpdate();
        }

        onFire?.Invoke();

        // 2. Fly. The body turns from the cannon's up to the landing spot's up on the way, so the
        //    camera turns with it and the player arrives standing the right way.
        //    The flight starts fast and slows down towards the end, arriving at Landing Speed.
        Vector3 up = from.up;
        float endSlope = EndSlope();
        for (float time = 0f; time < 1f;)
        {
            time = Mathf.Min(time + Time.fixedDeltaTime / flightTime, 1f);
            float t = Progress(time, endSlope);
            up = Vector3.Slerp(from.up, _landUp, Mathf.SmoothStep(0f, 1f, time)).normalized;

            Vector3 heading = Vector3.ProjectOnPlane(PathTangent(t), up);
            if (heading.sqrMagnitude > 0.0001f)
                forward = heading.normalized;
            forward = Vector3.ProjectOnPlane(forward, up);
            if (forward.sqrMagnitude < 0.0001f)
                forward = Vector3.ProjectOnPlane(from.forward, up);

            Place(PathPoint(t), Quaternion.LookRotation(forward.normalized, up), feetLocal);
            yield return new WaitForFixedUpdate();
        }

        // 3. Touch down: hand the player back to the controller, standing along the landing spot's up and
        //    still moving down onto it at Landing Speed, so it lands them like any other landing.
        Quaternion landed = Quaternion.LookRotation(Vector3.ProjectOnPlane(forward, _landUp).normalized, _landUp);
        Release(end - landed * feetLocal, landed);
        if (_landing != null)
        {
            _landing.Landed += OnPlayerLanded;
            _landing.Launch(-_landUp * landingSpeed, keepGravityLocked: true);
        }
    }

    // Works out where to touch down. With a collider on the target (a planet, say): aim from the muzzle at
    // the middle of it and land where that line meets its surface, standing upright on the surface there.
    // Without one: land on the target itself, standing along its green arrow.
    void UpdateLanding()
    {
        _landPoint = target.position;
        _landUp = target.up;

        Collider surface = FindSurface(target);
        if (surface == null)
            return;

        Vector3 from = Muzzle.position;
        Vector3 toward = surface.bounds.center - from;
        if (toward.sqrMagnitude > 0.0001f && surface.Raycast(new Ray(from, toward), out RaycastHit hit, toward.magnitude))
        {
            _landPoint = hit.point;
            _landUp = hit.normal;
        }
    }

    // The first solid collider on the target or its children.
    static Collider FindSurface(Transform target)
    {
        foreach (Collider collider in target.GetComponentsInChildren<Collider>())
            if (collider.enabled && !collider.isTrigger)
                return collider;
        return null;
    }

    void OnPlayerLanded(float speed)
    {
        if (_landing != null)
            _landing.Landed -= OnPlayerLanded;
        _landing = null;
        onLand?.Invoke();
    }

    // How fast the path is still moving at the end, as a share of its average speed, so that the
    // player arrives at Landing Speed.
    float EndSlope()
    {
        float lastStretch = 3f * (arcHeight + 0.0001f);   // length of the path's end direction (per unit t)
        return Mathf.Clamp(landingSpeed * flightTime / lastStretch, 0f, 1f);
    }

    // Maps flight time (0..1) to a point along the path (0..1): leaves the cannon quickly, slows down at the
    // end. (A cubic Hermite curve; slopes between 0 and 3 keep it moving forwards the whole way.)
    static float Progress(float time, float endSlope)
    {
        const float startSlope = 1.5f;
        float t2 = time * time, t3 = t2 * time;
        return (t3 - 2f * t2 + time) * startSlope + (-2f * t3 + 3f * t2) + (t3 - t2) * endSlope;
    }

    // Moves the body so its feet are at "feet".
    void Place(Vector3 feet, Quaternion rotation, Vector3 feetLocal)
    {
        _body.MovePosition(feet - rotation * feetLocal);
        _body.MoveRotation(rotation);
    }

    void Release(Vector3 position, Quaternion rotation)
    {
        GravityCharacterController player = _passenger;
        _passenger = null;
        _readyTime = Time.time + cooldown;
        if (player == null)
            return;

        _body.isKinematic = false;
        _body.WakeUp();
        player.Teleport(position, rotation);
        player.enabled = true;
        _landing = player;
    }

    // If the cannon is switched off mid-flight, drop the player where they are instead of leaving them stuck.
    void OnDisable()
    {
        if (_passenger != null && _body != null)
            Release(_body.position, _body.rotation);
        if (_landing != null)
            _landing.Landed -= OnPlayerLanded;
        _landing = null;
    }

    // The bottom of the player's capsule, relative to its pivot (before rotation).
    static Vector3 FeetLocal(GravityCharacterController player)
    {
        CapsuleCollider capsule = player.GetComponent<CapsuleCollider>();
        Vector3 local = capsule.center + Vector3.down * (capsule.height * 0.5f);
        return Vector3.Scale(local, player.transform.lossyScale);
    }

    // The flight path: out of the muzzle along its up, over the top, and straight down onto the landing point.
    Vector3 PathPoint(float t)
    {
        Transform from = Muzzle;
        Vector3 p0 = from.position;
        Vector3 p1 = p0 + from.up * arcHeight;
        Vector3 p3 = _landPoint + _landUp * 0.02f;
        Vector3 p2 = p3 + _landUp * arcHeight;

        float u = 1f - t;
        return u * u * u * p0 + 3f * u * u * t * p1 + 3f * u * t * t * p2 + t * t * t * p3;
    }

    Vector3 PathTangent(float t)
    {
        const float h = 0.01f;
        return PathPoint(Mathf.Min(t + h, 1f)) - PathPoint(Mathf.Max(t - h, 0f));
    }

    void OnDrawGizmos()
    {
        if (target == null || _passenger != null)
            return;

        UpdateLanding();
        Gizmos.color = Color.yellow;
        Vector3 previous = PathPoint(0f);
        for (int i = 1; i <= 40; i++)
        {
            Vector3 next = PathPoint(i / 40f);
            Gizmos.DrawLine(previous, next);
            previous = next;
        }

        Gizmos.DrawWireSphere(_landPoint, 0.3f);
        Gizmos.DrawLine(_landPoint, _landPoint + _landUp * 1.5f);
    }
}
