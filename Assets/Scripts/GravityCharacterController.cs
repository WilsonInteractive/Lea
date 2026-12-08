using System;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Serialization;

// Third person character for planets of any shape (Mario Galaxy style).
//
// Which way is up?
//   On the ground: the surface under the feet (or the gravity field, if Align To Surface is off).
//   In the air:    whatever it was at take-off. A jump is a clean arc relative to the face you jumped
//                  from - gravity does not bend towards the planet's centre as you rise.
//   Off an edge:   the lock lets go once there is nothing to land on underneath. Gravity then swings
//                  towards the nearest surface, so you curve around the edge onto the next face.
//
// Setup: Rigidbody + CapsuleCollider (Direction: Y-Axis) on the player. Planets only need colliders.
// (Unity's CharacterController can't do this: its capsule can never tilt away from world up.)
[DisallowMultipleComponent]
[RequireComponent(typeof(Rigidbody), typeof(CapsuleCollider))]
public class GravityCharacterController : MonoBehaviour
{
    [Header("Movement")]
    [Tooltip("Top speed in units per second.")]
    [FormerlySerializedAs("walkSpeed")]
    public float moveSpeed = 6f;

    [Tooltip("How quickly the character gets up to speed on the ground.")]
    public float acceleration = 60f;

    [Tooltip("How quickly the character stops on the ground when you let go.")]
    public float deceleration = 70f;

    [Tooltip("How quickly the character can change direction in the air.")]
    public float airAcceleration = 25f;

    [Tooltip("How quickly sideways speed fades in the air when you let go. 0 keeps all momentum.")]
    public float airDeceleration = 5f;

    [Tooltip("How fast the character turns to face where it is heading, in degrees per second.")]
    public float turnSpeedDegrees = 720f;

    [Header("Jump")]
    [Tooltip("Height of a full jump, in units.")]
    public float jumpHeight = 2f;

    [Tooltip("Gravity strength in units per second squared.")]
    public float gravity = 30f;

    [Tooltip("Extra gravity while falling, for a snappier landing. 1 = same as rising.")]
    public float fallGravityMultiplier = 1.5f;

    [Tooltip("Extra gravity while rising after the jump button is released, so a tap is a short hop. 1 = jumps are always full height.")]
    public float shortHopGravityMultiplier = 2.5f;

    [Tooltip("Fastest falling speed, in units per second.")]
    public float maxFallSpeed = 40f;

    [Tooltip("You can still jump this many seconds after running off a ledge.")]
    public float coyoteTime = 0.12f;

    [Tooltip("A jump pressed this many seconds before landing still happens.")]
    public float jumpBufferTime = 0.15f;

    [Tooltip("Extra jumps allowed in mid-air. 1 = double jump.")]
    [Min(0)] public int airJumps = 0;

    [Header("Ground")]
    [Tooltip("Layers the character can stand on.")]
    public LayerMask groundLayers = ~(1 << 2);

    [Tooltip("Steepest change of slope the character can walk onto. Anything sharper is a wall (going up) or a ledge (going down).")]
    [Range(1f, 89f)] public float maxGroundAngle = 50f;

    [Tooltip("How far below the feet the character will reach to stay glued to the ground over bumps, creases and small steps.")]
    [Min(0f)] public float groundSnapDistance = 0.4f;

    [Header("Which way is up")]
    [Tooltip("ON: stand upright on whatever surface is under the feet, so any shape of planet works.\nOFF: only gravity fields (PlanetGravity, BoxGravity, DirectionalGravity) decide which way is up; slopes stay slopes.")]
    public bool alignToSurface = true;

    [Tooltip("Surfaces on these layers turn the character upright. Take props and platforms off this mask if they should not act like little planets.")]
    public LayerMask alignLayers = ~0;

    [Tooltip("How quickly the body leans to match a new up direction. Higher = snappier.")]
    [Min(0.1f)] public float uprightSpeed = 12f;

    [Tooltip("ON: gravity keeps the direction it had at take-off for as long as there is ground to land on below, so jumps never bend.\nOFF: gravity keeps following the surface or field under the character while airborne (curved jumps, for small round planets).")]
    public bool lockGravityInAir = true;

    [Tooltip("How far below the character looks for ground when deciding whether to keep gravity locked in the air.")]
    [Min(0f)] public float groundSearchDistance = 15f;

    [Tooltip("How fast gravity swings to a new direction once the lock lets go, in degrees per second.")]
    [Min(1f)] public float airReorientSpeed = 300f;

    [Header("References")]
    [Tooltip("Movement is relative to this camera. Uses the main camera when left empty.")]
    public Transform cameraTransform;

    [Tooltip("Move action (Vector2). Uses Player/Move from the project-wide actions when left empty.")]
    [FormerlySerializedAs("walkInput")]
    public InputActionReference moveAction;

    [Tooltip("Jump action (Button). Uses Player/Jump from the project-wide actions when left empty.")]
    [FormerlySerializedAs("jumpInput")]
    public InputActionReference jumpAction;

    [Tooltip("Turn off to drive the character from code instead (SetMoveInput, PressJump, ReleaseJump).")]
    public bool usePlayerInput = true;

    // ---------------------------------------------------------------------------------------------
    // Read-only state for animation, cameras and gameplay.

    public bool IsGrounded => _grounded;

    // The direction the body is standing along. Smoothed.
    public Vector3 Up => _up;

    // The opposite of the direction gravity is pulling. Not smoothed.
    public Vector3 GravityUp => _gravityUp;

    // True while airborne with gravity held at its take-off direction.
    public bool IsGravityLocked => !_grounded && _gravityLocked;

    public Vector3 GroundNormal => _groundNormal;
    public Vector3 Velocity => _rb != null ? RealVelocity(_rb.linearVelocity) : Vector3.zero;
    public Vector2 MoveInput => _moveInput;

    public event Action Jumped;
    public event Action<float> Landed;   // passes the speed the character hit the ground at

    // ---------------------------------------------------------------------------------------------

    const float k_Skin = 0.02f;               // the ground probe is this much thinner than the capsule
    const float k_GroundTolerance = 0.03f;    // how close counts as touching when coming down
    const float k_MaxLandingRiseSpeed = 0.5f;
    const float k_MaxSnapSpeed = 10f;
    const float k_GroundAlignRate = 720f;     // degrees per second gravity may swing while walking over creases
    const float k_LedgeGrace = 0.08f;         // seconds with nothing to land on before gravity starts to bend
    const float k_RelockFraction = 0.6f;      // once bending, keep going until the ground below is comfortably walkable
    const float k_WedgedJumpDelay = 0.15f;    // resting on something we can't stand on for this long: allow a jump out

    struct GroundProbe
    {
        public bool grounded;
        public Vector3 normal;        // the plane we move along
        public Vector3 point;
        public float gap;             // how far the feet are from that plane (0 = touching)
        public float drop;            // how far the feet would fall, straight down, before touching
        public Collider collider;
        public bool hasAlignNormal;   // this step found a surface to stand upright on
        public Vector3 alignNormal;
    }

    Rigidbody _rb;
    CapsuleCollider _capsule;
    PhysicsMaterial _slippery;
    readonly RaycastHit[] _hits = new RaycastHit[16];

    // Capsule measurements in world units, relative to the rigidbody position (rotation applied separately).
    float _radius;
    float _height;
    Vector3 _footLocal;     // centre of the bottom sphere
    Vector3 _centerLocal;

    // Orientation
    Vector3 _gravityUp = Vector3.up;   // logic: opposite of gravity
    Vector3 _up = Vector3.up;          // body: eases towards _gravityUp
    Vector3 _forward = Vector3.forward;
    Vector3 _inputForward = Vector3.forward;   // stands in for the camera when there isn't one

    // Velocity we give the rigidbody on top of the character's own movement. It is taken out again when the
    // rigidbody's velocity is read back, so neither is ever mistaken for movement.
    Vector3 _pivotVelocity;    // keeps the feet in place while the body leans
    Vector3 _snapVelocity;     // closes the gap between the feet and the ground
    Vector3 _snapNormal;       // the surface that snap runs into
    Vector3 _sentVelocity;     // everything last sent to the rigidbody

    // Ground
    bool _grounded;
    Vector3 _groundNormal = Vector3.up;
    Vector3 _blockNormal;
    bool _supportContact;
    float _wedgedTime;
    float _timeSinceGrounded;
    bool _hasLastGround;
    Collider _lastGroundCollider;
    Vector3 _lastGroundLocal;
    Vector3 _lastGroundWorld;

    // Moving ground
    Rigidbody _groundBody;
    Vector3 _groundVelocity;
    Vector3 _groundWorldPoint;
    Vector3 _groundLocalPoint;
    Quaternion _groundBodyRotation;

    // Air
    float _gravityScale = 1f;
    bool _gravityLocked;
    bool _bending;
    bool _freeFall;
    float _noGroundTimer;
    float _jumpHoldTimer;
    Vector3 _jumpOrigin;

    // Jump
    bool _ascending;
    bool _canShortHop;
    bool _jumpedSinceGrounded;
    int _airJumpsUsed;
    float _jumpBuffer;

    // Input
    InputAction _move;
    InputAction _jump;
    bool _enabledMove;
    bool _enabledJump;
    Vector2 _moveInput;
    bool _jumpHeld;

    // ---------------------------------------------------------------------------------------------
    // Code-driven control (AI, cutscenes, tests). Turn off Use Player Input first.

    public void SetMoveInput(Vector2 input)
    {
        _moveInput = Vector2.ClampMagnitude(input, 1f);
    }

    public void PressJump()
    {
        _jumpBuffer = Mathf.Max(jumpBufferTime, Time.fixedDeltaTime * 3f);
        _jumpHeld = true;
    }

    public void ReleaseJump()
    {
        _jumpHeld = false;
    }

    // Moves the character somewhere else instantly, standing along the given rotation.
    public void Teleport(Vector3 position, Quaternion rotation)
    {
        transform.SetPositionAndRotation(position, rotation);
        _rb.position = position;
        _rb.rotation = rotation;
        _rb.linearVelocity = Vector3.zero;
        _rb.angularVelocity = Vector3.zero;
        ResetState();
    }

    // Throws the character (springs, launch stars, knockback). Gravity follows the fields and surfaces
    // again straight away unless keepGravityLocked is set.
    public void Launch(Vector3 worldVelocity, bool keepGravityLocked = false)
    {
        _rb.linearVelocity = worldVelocity;
        _pivotVelocity = _snapVelocity = Vector3.zero;
        _sentVelocity = worldVelocity;
        _grounded = false;
        _ascending = Vector3.Dot(worldVelocity, _gravityUp) > 0f;
        _canShortHop = false;
        _jumpedSinceGrounded = true;
        _freeFall = !keepGravityLocked;
        _bending = false;
        _jumpHoldTimer = 0f;
        _noGroundTimer = 0f;
        _groundBody = null;
        _groundVelocity = Vector3.zero;
    }

    // ---------------------------------------------------------------------------------------------

    void Awake()
    {
        _rb = GetComponent<Rigidbody>();
        _capsule = GetComponent<CapsuleCollider>();
        ConfigureBody();
        MeasureCapsule();
    }

    void OnEnable()
    {
        ResetState();
        BindInput();
    }

    void OnDisable()
    {
        if (_enabledMove && _move != null) _move.Disable();
        if (_enabledJump && _jump != null) _jump.Disable();
        _enabledMove = _enabledJump = false;
        _moveInput = Vector2.zero;
        _jumpHeld = false;
    }

    void OnDestroy()
    {
        if (_slippery != null)
            Destroy(_slippery);
    }

    void ConfigureBody()
    {
        _rb.useGravity = false;     // we apply our own
        _rb.linearDamping = 0f;
        _rb.angularDamping = 0f;
        if (_rb.interpolation == RigidbodyInterpolation.None)
            _rb.interpolation = RigidbodyInterpolation.Interpolate;
        if (_rb.collisionDetectionMode == CollisionDetectionMode.Discrete)
            _rb.collisionDetectionMode = CollisionDetectionMode.Continuous;

        // The body is turned through its angular velocity so the motion is interpolated like everything else.
        // That needs rotation unfrozen, so make the body far too hard to spin for a collision to knock it over.
        _rb.constraints &= ~RigidbodyConstraints.FreezeRotation;
        _rb.automaticInertiaTensor = false;
        _rb.inertiaTensorRotation = Quaternion.identity;
        _rb.inertiaTensor = Vector3.one * 100000f;
        _rb.maxAngularVelocity = Mathf.Max(_rb.maxAngularVelocity, 50f);

        // No friction: we decide exactly how the character moves, and it must never stick to walls.
        if (_capsule.sharedMaterial == null)
        {
            _slippery = new PhysicsMaterial("Character (no friction)")
            {
                dynamicFriction = 0f,
                staticFriction = 0f,
                bounciness = 0f,
                frictionCombine = PhysicsMaterialCombine.Minimum,
                bounceCombine = PhysicsMaterialCombine.Minimum
            };
            _capsule.sharedMaterial = _slippery;
        }
    }

    // Call again if you change the capsule's size or the character's scale at runtime.
    public void MeasureCapsule()
    {
        if (_capsule.direction != 1)
            Debug.LogWarning("GravityCharacterController expects the CapsuleCollider's Direction to be Y-Axis.", this);

        Vector3 scale = transform.lossyScale;
        _radius = _capsule.radius * Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z));
        _height = Mathf.Max(_capsule.height * Mathf.Abs(scale.y), _radius * 2f);
        _centerLocal = Vector3.Scale(_capsule.center, scale);
        _footLocal = _centerLocal + Vector3.down * (_height * 0.5f - _radius);
    }

    void ResetState()
    {
        _gravityUp = _up = transform.up;
        _forward = _inputForward = transform.forward;
        _groundNormal = _gravityUp;
        _pivotVelocity = _snapVelocity = Vector3.zero;
        _sentVelocity = _rb != null ? _rb.linearVelocity : Vector3.zero;
        _blockNormal = Vector3.zero;
        _supportContact = false;
        _wedgedTime = 0f;
        _grounded = false;
        _hasLastGround = false;
        _lastGroundCollider = null;
        _groundBody = null;
        _groundVelocity = Vector3.zero;
        _gravityLocked = false;
        _bending = false;
        _freeFall = false;
        _noGroundTimer = 0f;
        _jumpHoldTimer = 0f;
        _ascending = false;
        _canShortHop = false;
        _jumpedSinceGrounded = false;
        _airJumpsUsed = 0;
        _jumpBuffer = 0f;
        _timeSinceGrounded = 100f;   // not standing on anything yet: no free jump in mid-air
    }

    // ---------------------------------------------------------------------------------------------
    // Input

    void BindInput()
    {
        _move = moveAction != null ? moveAction.action : FindProjectAction("Player/Move");
        _jump = jumpAction != null ? jumpAction.action : FindProjectAction("Player/Jump");

        if (_move != null && !_move.enabled) { _move.Enable(); _enabledMove = true; }
        if (_jump != null && !_jump.enabled) { _jump.Enable(); _enabledJump = true; }

        if (cameraTransform == null && Camera.main != null)
            cameraTransform = Camera.main.transform;
    }

    static InputAction FindProjectAction(string path)
    {
        InputActionAsset actions = InputSystem.actions;
        return actions != null ? actions.FindAction(path) : null;
    }

    void Update()
    {
        if (!usePlayerInput)
            return;

        if (_move != null)
            _moveInput = Vector2.ClampMagnitude(_move.ReadValue<Vector2>(), 1f);

        if (_jump != null)
        {
            // Presses are caught here (every frame) and used in FixedUpdate, so none are missed.
            if (_jump.WasPressedThisFrame())
                _jumpBuffer = Mathf.Max(jumpBufferTime, Time.fixedDeltaTime * 3f);
            _jumpHeld = _jump.IsPressed();
        }
    }

    // ---------------------------------------------------------------------------------------------
    // The physics step

    void FixedUpdate()
    {
        float dt = Time.deltaTime;
        if (dt <= 0f)
            return;

        Vector3 position = _rb.position;
        Quaternion rotation = _rb.rotation;
        Vector3 foot = position + rotation * _footLocal;      // centre of the capsule's bottom sphere
        Vector3 center = position + rotation * _centerLocal;

        // How the character itself is moving, without what last step added to lean and to stay on the ground.
        Vector3 velocity = RealVelocity(_rb.linearVelocity);
        _snapVelocity = Vector3.zero;

        bool wasGrounded = _grounded;
        Vector3 previousNormal = _groundNormal;
        Vector3 previousUp = _gravityUp;
        float airTime = _timeSinceGrounded;
        float fallSpeed = Mathf.Max(0f, -Vector3.Dot(velocity - _groundVelocity, _gravityUp));

        // 1. What are we standing on?
        GroundProbe ground = ProbeGround(foot, velocity, dt);
        _grounded = ground.grounded;
        TrackMovingGround(ground, position, dt);

        // 2. Which way is up?
        Quaternion airTurn = UpdateGravityUp(ground, center, dt);

        bool landing = _grounded && !wasGrounded;
        if (_grounded)
        {
            _groundNormal = ground.normal;
            RememberGroundPoint(ground);
            _timeSinceGrounded = 0f;
            _wedgedTime = 0f;
            _jumpedSinceGrounded = false;
            _airJumpsUsed = 0;

            if (landing)
            {
                // The ground absorbs the fall. It must not turn into a slide down the slope.
                velocity -= previousUp * Vector3.Dot(velocity - _groundVelocity, previousUp);
                previousNormal = previousUp;
                if (airTime > 0.1f)
                    Landed?.Invoke(fallSpeed);
            }
        }
        else
        {
            _groundNormal = _gravityUp;
            _timeSinceGrounded += dt;

            // When gravity swings round in the air our momentum swings with it (unless we were thrown).
            // Running or jumping off an edge then carries us around it instead of out into space, and with
            // the gravity lock off a jump keeps its shape all the way around a small planet.
            if (!_freeFall)
                velocity = airTurn * velocity;

            // Held up by things we can't stand on (wedged in a groove, perched on a spike)?
            bool resting = _supportContact && Mathf.Abs(Vector3.Dot(velocity, _gravityUp)) < 0.5f;
            _wedgedTime = resting ? _wedgedTime + dt : 0f;
        }

        // 3. Move.
        Vector3 wishDirection = WishDirection(_groundNormal);
        velocity = _grounded
            ? GroundedVelocity(velocity, ground, wishDirection, previousNormal, landing ? previousUp : Vector3.zero, fallSpeed, dt)
            : AirborneVelocity(velocity, wishDirection, dt);

        // 4. Jump.
        TryJump(ref velocity, ground, center, dt);

        // 5. Stand upright and face the way we're going.
        Vector3 angularVelocity = UpdatePose(wishDirection, foot, rotation, dt);

        _sentVelocity = velocity + _pivotVelocity + _snapVelocity;
        _rb.linearVelocity = _sentVelocity;
        _rb.angularVelocity = angularVelocity;

        _blockNormal = Vector3.zero;
        _supportContact = false;
        _jumpBuffer -= dt;
        _jumpHoldTimer -= dt;
    }

    // The character's own velocity (measured at the feet), from the rigidbody's.
    Vector3 RealVelocity(Vector3 actual)
    {
        // The ground stops as much of the snap as it has to; whatever it did not stop is still in there.
        // (Touching down on a slope it stops only the part pointing into the slope. Left in, the rest would
        // turn into a slide.)
        Vector3 leftover = _snapVelocity;
        float into = -Vector3.Dot(_snapVelocity, _snapNormal);
        if (into > 0f)
            leftover += _snapNormal * Mathf.Clamp(Vector3.Dot(actual - _sentVelocity, _snapNormal), 0f, into);

        return actual - _pivotVelocity - leftover;
    }

    // ---------------------------------------------------------------------------------------------
    // Ground

    GroundProbe ProbeGround(Vector3 foot, Vector3 velocity, float dt)
    {
        GroundProbe result = default;
        Vector3 up = _gravityUp;
        float riseSpeed = Vector3.Dot(velocity - _groundVelocity, up);

        // On the way up from a jump we never count as grounded, however close the ground still is.
        if (_ascending)
        {
            if (riseSpeed > 0f)
                return result;
            _ascending = false;
            _canShortHop = false;
        }

        float reach;
        if (_grounded)
        {
            reach = groundSnapDistance;   // stay glued over bumps, creases and small steps
        }
        else
        {
            if (riseSpeed > k_MaxLandingRiseSpeed)
                return result;
            reach = k_GroundTolerance + Mathf.Max(0f, -riseSpeed) * dt;   // land exactly on the surface this step
        }

        float minDot = Mathf.Cos(maxGroundAngle * Mathf.Deg2Rad);

        // Is there ground we could stand on under the middle of the feet? If not we are over an edge, however
        // much of the capsule is still touching it, and it is time to fall. (The allowance is for rolling over
        // a crease: the middle of the feet is briefly a little way above the next face.)
        float creaseAllowance = Mathf.Min(_radius * (1f / minDot - 1f), _radius);
        if (!Raycast(foot, -up, _radius + reach + creaseAllowance, out RaycastHit ray))
            return result;
        float rayDot = Vector3.Dot(ray.normal, up);
        if (rayDot < minDot)
            return result;
        float rayGap = ray.distance - _radius;

        // What are the feet resting on? A ball the size of the feet, dropped from just above them. Rolling over
        // an edge it reports the direction of the push from that edge, which is what makes creases and small
        // steps smooth instead of bumpy.
        float lift = Mathf.Min(0.1f, _radius * 0.5f);
        float castRadius = Mathf.Max(_radius - k_Skin, 0.01f);
        bool onContact = false;
        if (SphereCast(foot + up * lift, castRadius, -up, lift + reach + k_Skin * 3f, out RaycastHit sphere))
        {
            float dot = Vector3.Dot(sphere.normal, up);
            float gap = sphere.distance - lift - k_Skin / Mathf.Max(dot, 0.25f);   // the thinner ball touches a slope later
            if (dot >= minDot && gap <= reach)
            {
                onContact = true;
                result.normal = sphere.normal;
                result.point = sphere.point;
                result.collider = sphere.collider;
                result.gap = gap * dot;
                result.drop = gap;
            }
        }

        if (!onContact)
        {
            // Nothing walkable touching the feet (or leaning on something too steep, like the foot of a wall):
            // go by the ground straight below.
            if (rayGap > reach)
                return result;
            result.normal = ray.normal;
            result.point = ray.point;
            result.collider = ray.collider;
            result.gap = rayGap * rayDot;
            result.drop = rayGap;
        }

        result.grounded = true;

        // Should this surface turn us upright?
        if (alignToSurface && InMask(alignLayers, ray.collider))
        {
            Vector3 candidate = onContact && InMask(alignLayers, sphere.collider) ? sphere.normal : ray.normal;

            // Rolling over a crease, the push turns towards the face we are moving onto: follow it.
            // Rolling over a ledge or a step, it turns away from the ground below: ignore it, or we'd tip over.
            if (Vector3.Angle(candidate, ray.normal) <= Vector3.Angle(up, ray.normal) + 1f)
            {
                result.hasAlignNormal = true;
                result.alignNormal = candidate;
            }
        }

        return result;
    }

    void RememberGroundPoint(in GroundProbe ground)
    {
        _hasLastGround = true;
        _lastGroundCollider = ground.collider;
        _lastGroundWorld = ground.point;
        _lastGroundLocal = ground.collider.transform.InverseTransformPoint(ground.point);
    }

    // Standing on something that moves (a rotating planet, a lift): work out how fast the spot under us is going.
    void TrackMovingGround(in GroundProbe ground, Vector3 position, float dt)
    {
        Rigidbody body = ground.grounded ? ground.collider.attachedRigidbody : null;
        if (body != null && !body.isKinematic && body.mass < _rb.mass)
            body = null;   // light props don't carry us around

        if (body == null)
        {
            _groundBody = null;
            _groundVelocity = Vector3.zero;
            return;
        }

        if (body == _groundBody)
        {
            Vector3 carried = body.position + body.rotation * _groundLocalPoint;
            _groundVelocity = (carried - _groundWorldPoint) / dt;

            Quaternion turn = body.rotation * Quaternion.Inverse(_groundBodyRotation);
            _forward = turn * _forward;
            _inputForward = turn * _inputForward;
        }
        else
        {
            _groundVelocity = Vector3.zero;   // first step on it: measured from the next step on
        }

        _groundBody = body;
        _groundWorldPoint = position;
        _groundLocalPoint = Quaternion.Inverse(body.rotation) * (position - body.position);
        _groundBodyRotation = body.rotation;
    }

    // ---------------------------------------------------------------------------------------------
    // Up

    // Returns how far gravity swung round this step while airborne (identity on the ground or while locked).
    Quaternion UpdateGravityUp(in GroundProbe ground, Vector3 center, float dt)
    {
        GravitySource source = GravitySource.Find(center, out Vector3 fieldUp);
        _gravityScale = source != null ? source.gravityScale : 1f;

        if (_grounded)
        {
            Vector3 target = _gravityUp;
            if (alignToSurface)
            {
                if (ground.hasAlignNormal)
                    target = ground.alignNormal;
            }
            else if (source != null)
            {
                target = fieldUp;
            }

            _gravityUp = Turn(_gravityUp, target, k_GroundAlignRate * dt);
            _gravityLocked = false;
            _bending = false;
            _freeFall = false;
            _noGroundTimer = 0f;
            return Quaternion.identity;
        }

        // Airborne. Keep gravity where it was at take-off while there is something to land on below.
        bool held = false;
        bool hasBelow = false;
        RaycastHit below = default;

        if (lockGravityInAir && !_freeFall)
        {
            if (_jumpHoldTimer > 0f && Vector3.Dot(center - _jumpOrigin, _gravityUp) > -0.25f)
            {
                // A jump never bends on its way up and back down to where it started, whatever passes underneath.
                held = true;
            }
            else
            {
                hasBelow = Raycast(center, -_gravityUp, groundSearchDistance, out below);
                float limit = _bending ? maxGroundAngle * k_RelockFraction : maxGroundAngle;

                if (hasBelow && Vector3.Angle(below.normal, _gravityUp) <= limit)
                {
                    held = true;
                    _bending = false;
                    _noGroundTimer = 0f;
                }
                else
                {
                    _noGroundTimer += dt;
                    held = !_bending && _noGroundTimer < k_LedgeGrace;
                }
            }
        }
        else if (alignToSurface)
        {
            hasBelow = Raycast(center, -_gravityUp, groundSearchDistance, out below);
        }

        _gravityLocked = held;
        if (held)
            return Quaternion.identity;

        // Nothing to land on (we went over an edge, or were launched): bend gravity towards somewhere to stand.
        _bending = true;
        Vector3 bendTarget;

        if (alignToSurface)
        {
            if (hasBelow && InMask(alignLayers, below.collider))
            {
                bendTarget = below.normal;   // a surface below, just too steep as things are: face it
            }
            else if (TryGetEdgeWrap(center, out Vector3 wrapUp, out float wrapDistance) && (source == null || wrapDistance <= _height * 2f))
            {
                bendTarget = wrapUp;         // swing around the edge we just left
            }
            else if (source != null)
            {
                bendTarget = fieldUp;        // open space: fall towards the planet
            }
            else
            {
                return Quaternion.identity;
            }
        }
        else
        {
            if (source == null)
                return Quaternion.identity;
            bendTarget = fieldUp;
        }

        Vector3 before = _gravityUp;
        _gravityUp = Turn(_gravityUp, bendTarget, airReorientSpeed * dt);
        return Quaternion.FromToRotation(before, _gravityUp);
    }

    // Up as seen from the last spot we stood on. Pulling against it swings us around an edge onto the next face.
    bool TryGetEdgeWrap(Vector3 center, out Vector3 up, out float distance)
    {
        up = default;
        distance = 0f;
        if (!_hasLastGround)
            return false;

        Vector3 point = _lastGroundCollider != null
            ? _lastGroundCollider.transform.TransformPoint(_lastGroundLocal)
            : _lastGroundWorld;

        Vector3 offset = center - point;
        distance = offset.magnitude;
        if (distance < 0.001f)
            return false;

        up = offset / distance;
        return true;
    }

    // ---------------------------------------------------------------------------------------------
    // Velocity

    // The direction the player is asking for, flat against the given plane, relative to the camera.
    Vector3 WishDirection(Vector3 planeNormal)
    {
        if (_moveInput.sqrMagnitude < 0.0001f)
            return Vector3.zero;

        Vector3 forward;
        if (cameraTransform != null)
        {
            forward = Vector3.ProjectOnPlane(cameraTransform.forward, planeNormal);
            if (forward.sqrMagnitude < 0.0025f)   // camera looking straight down (or up) at us
                forward = Vector3.ProjectOnPlane(cameraTransform.up, planeNormal);
        }
        else
        {
            forward = Vector3.ProjectOnPlane(_inputForward, planeNormal);
        }

        if (forward.sqrMagnitude < 0.000001f)
            return Vector3.zero;

        forward.Normalize();
        Vector3 right = Vector3.Cross(planeNormal, forward);
        return forward * _moveInput.y + right * _moveInput.x;
    }

    // landingAlong: the up direction we were falling against if this is the step we touch down, else zero.
    Vector3 GroundedVelocity(Vector3 velocity, in GroundProbe ground, Vector3 wishDirection, Vector3 previousNormal, Vector3 landingAlong, float fallSpeed, float dt)
    {
        Vector3 normal = ground.normal;
        Vector3 relative = velocity - _groundVelocity;   // relative to whatever we're standing on

        // When the ground changes angle under us, keep our speed and just re-aim it along the new face.
        Vector3 lateral = Vector3.ProjectOnPlane(relative, normal);
        float projected = lateral.magnitude;
        float speed = Mathf.Max(projected, Vector3.ProjectOnPlane(relative, previousNormal).magnitude);
        if (projected > 0.0001f)
            lateral *= Mathf.Min(speed / projected, 2f);

        Vector3 wish = AvoidPushingIntoWalls(wishDirection * moveSpeed, normal);
        float rate = wish.sqrMagnitude > 0.0001f ? acceleration : deceleration;
        lateral = Vector3.MoveTowards(lateral, wish, rate * dt);

        // Close any gap to the ground within this step. This is what keeps us glued to a curved planet; there
        // is no gravity while standing. Normally straight into the surface, so it can never cause a slide;
        // when touching down, along the way we were falling, so we land right below where we were.
        float limit = Mathf.Max(k_MaxSnapSpeed, fallSpeed);
        _snapVelocity = landingAlong != Vector3.zero
            ? -landingAlong * Mathf.Clamp(ground.drop / dt, 0f, limit)
            : -normal * Mathf.Clamp(ground.gap / dt, 0f, limit);
        _snapNormal = normal;

        return _groundVelocity + lateral;
    }

    Vector3 AirborneVelocity(Vector3 velocity, Vector3 wishDirection, float dt)
    {
        Vector3 up = _gravityUp;
        float rise = Vector3.Dot(velocity, up);
        Vector3 lateral = velocity - up * rise;

        if (wishDirection.sqrMagnitude > 0.0001f)
            lateral = Vector3.MoveTowards(lateral, AvoidPushingIntoWalls(wishDirection * moveSpeed, up), airAcceleration * dt);
        else
            lateral = Vector3.MoveTowards(lateral, Vector3.zero, airDeceleration * dt);

        float pull = gravity * _gravityScale;
        if (rise <= 0f)
            pull *= fallGravityMultiplier;
        else if (_canShortHop && !_jumpHeld)
            pull *= shortHopGravityMultiplier;

        rise = Mathf.Max(rise - pull * dt, -maxFallSpeed);
        return lateral + up * rise;
    }

    // Takes away the part of a wish that points into a surface too steep to stand on. Stops the character
    // grinding its way up steep slopes, and makes it slide cleanly along walls.
    Vector3 AvoidPushingIntoWalls(Vector3 wish, Vector3 planeNormal)
    {
        if (_blockNormal.sqrMagnitude < 0.0001f)
            return wish;

        Vector3 away = Vector3.ProjectOnPlane(_blockNormal, planeNormal);
        if (away.sqrMagnitude < 0.0001f)
            return wish;

        away.Normalize();
        float into = Vector3.Dot(wish, away);
        return into < 0f ? wish - away * into : wish;
    }

    void OnCollisionEnter(Collision collision)
    {
        ReadContacts(collision);
    }

    void OnCollisionStay(Collision collision)
    {
        ReadContacts(collision);
    }

    void ReadContacts(Collision collision)
    {
        float minDot = Mathf.Cos(maxGroundAngle * Mathf.Deg2Rad);
        for (int i = 0; i < collision.contactCount; i++)
        {
            Vector3 normal = collision.GetContact(i).normal;
            float upDot = Vector3.Dot(normal, _gravityUp);
            if (upDot > 0.2f)
                _supportContact = true;         // something is holding us up
            if (upDot < minDot && upDot > -0.7f)
                _blockNormal += normal;         // too steep to stand on, but not a ceiling
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Jump

    void TryJump(ref Vector3 velocity, in GroundProbe ground, Vector3 center, float dt)
    {
        if (_jumpBuffer <= 0f)
            return;

        // Coming in to land, or crossing a dip: touch down first, so every jump starts from the ground
        // and reaches the same height. The buffer keeps the press alive for the step or two that takes.
        if (_grounded && ground.gap > 0.05f)
            return;

        bool fromGround = _grounded
            || (_timeSinceGrounded <= coyoteTime && !_jumpedSinceGrounded)
            || _wedgedTime >= k_WedgedJumpDelay;

        if (!fromGround)
        {
            if (_airJumpsUsed >= airJumps)
                return;
            _airJumpsUsed++;
        }

        // Jump straight off the surface we're on, even if gravity is still catching up with it.
        if (_grounded && alignToSurface && ground.hasAlignNormal)
            _gravityUp = ground.alignNormal;

        Vector3 up = _gravityUp;
        float pull = Mathf.Max(gravity * _gravityScale, 0f);
        float height = Mathf.Max(jumpHeight, 0f);

        // Take half a step of gravity off, so the top of the jump lands on Jump Height instead of a little above.
        float jumpSpeed = Mathf.Max(Mathf.Sqrt(2f * pull * height) - 0.5f * pull * dt, 0f);

        _snapVelocity = Vector3.zero;
        Vector3 carried = _grounded ? _groundVelocity : Vector3.zero;
        Vector3 relative = velocity - carried;
        relative += up * (jumpSpeed - Vector3.Dot(relative, up));   // also cancels any falling speed
        velocity = carried + relative;

        // Hold gravity exactly where it is for the length of a full jump. This is what makes a jump a clean
        // arc: nothing passing underneath, and no gravity field, can bend it.
        float fallPull = pull * Mathf.Max(fallGravityMultiplier, 0.01f);
        _jumpHoldTimer = pull > 0.0001f ? jumpSpeed / pull + Mathf.Sqrt(2f * height / fallPull) + 0.1f : 0f;
        _jumpOrigin = center;

        _grounded = false;
        _ascending = true;
        _canShortHop = true;
        _jumpedSinceGrounded = true;
        _gravityLocked = lockGravityInAir;
        _bending = false;
        _freeFall = false;
        _noGroundTimer = 0f;
        _wedgedTime = 0f;
        _jumpBuffer = 0f;

        Jumped?.Invoke();
    }

    // ---------------------------------------------------------------------------------------------
    // Pose

    Vector3 UpdatePose(Vector3 wishDirection, Vector3 foot, Quaternion rotation, float dt)
    {
        // Lean the body towards the gravity up.
        float lean = Vector3.Angle(_up, _gravityUp);
        if (lean > 0.05f)
        {
            float t = 1f - Mathf.Exp(-uprightSpeed * dt);
            Quaternion step = Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(_up, _gravityUp), t);
            _up = (step * _up).normalized;
            _forward = step * _forward;
            _inputForward = step * _inputForward;
        }
        else
        {
            _up = _gravityUp;
        }

        _forward = FlatDirection(_forward, _up);
        _inputForward = FlatDirection(_inputForward, _up);

        // Turn to face the way we're heading.
        Vector3 heading = Vector3.ProjectOnPlane(wishDirection, _up);
        if (heading.sqrMagnitude > 0.0001f)
        {
            float angle = Vector3.SignedAngle(_forward, heading, _up);
            float maxStep = turnSpeedDegrees * dt;
            _forward = Quaternion.AngleAxis(Mathf.Clamp(angle, -maxStep, maxStep), _up) * _forward;
            _forward = FlatDirection(_forward, _up);
        }

        // Turn the rigidbody there over this physics step.
        Quaternion target = Quaternion.LookRotation(_forward, _up);
        Quaternion delta = target * Quaternion.Inverse(rotation);
        delta.ToAngleAxis(out float degrees, out Vector3 axis);
        if (degrees > 180f)
            degrees -= 360f;

        bool turning = Mathf.Abs(degrees) > 0.001f && axis.sqrMagnitude > 0.5f && !float.IsNaN(axis.x);
        if (!turning)
        {
            _pivotVelocity = Vector3.zero;
            return Vector3.zero;
        }

        float maxDegrees = _rb.maxAngularVelocity * Mathf.Rad2Deg * dt * 0.95f;
        degrees = Mathf.Clamp(degrees, -maxDegrees, maxDegrees);
        delta = Quaternion.AngleAxis(degrees, axis);

        // On the ground, lean about the feet rather than the middle, so they are neither lifted nor buried.
        if (_grounded)
        {
            Vector3 arm = foot - _rb.worldCenterOfMass;
            _pivotVelocity = (arm - delta * arm) / dt;
        }
        else
        {
            _pivotVelocity = Vector3.zero;
        }

        return axis * (degrees * Mathf.Deg2Rad / dt);
    }

    // ---------------------------------------------------------------------------------------------
    // Helpers

    static Vector3 Turn(Vector3 from, Vector3 to, float maxDegrees)
    {
        return Vector3.RotateTowards(from, to, maxDegrees * Mathf.Deg2Rad, 0f).normalized;
    }

    // "direction" flattened against "up". Never returns zero.
    static Vector3 FlatDirection(Vector3 direction, Vector3 up)
    {
        Vector3 flat = Vector3.ProjectOnPlane(direction, up);
        if (flat.sqrMagnitude < 0.000001f)
            flat = Vector3.ProjectOnPlane(Mathf.Abs(up.y) < 0.9f ? Vector3.up : Vector3.forward, up);
        return flat.normalized;
    }

    static bool InMask(LayerMask mask, Collider collider)
    {
        return (mask.value & (1 << collider.gameObject.layer)) != 0;
    }

    bool SphereCast(Vector3 origin, float radius, Vector3 direction, float distance, out RaycastHit closest)
    {
        int count = Physics.SphereCastNonAlloc(origin, radius, direction, _hits, distance, groundLayers, QueryTriggerInteraction.Ignore);
        return Closest(count, true, out closest);
    }

    bool Raycast(Vector3 origin, Vector3 direction, float distance, out RaycastHit closest)
    {
        int count = Physics.RaycastNonAlloc(origin, direction, _hits, distance, groundLayers, QueryTriggerInteraction.Ignore);
        return Closest(count, false, out closest);
    }

    bool Closest(int count, bool isSweep, out RaycastHit closest)
    {
        closest = default;
        bool found = false;
        float best = float.MaxValue;

        for (int i = 0; i < count; i++)
        {
            RaycastHit hit = _hits[i];
            if (hit.collider.attachedRigidbody == _rb)
                continue;   // ourselves
            if (isSweep && hit.distance <= 0f)
                continue;   // already overlapping at the start of the sweep: not a surface below us
            if (hit.distance < best)
            {
                best = hit.distance;
                closest = hit;
                found = true;
            }
        }

        return found;
    }

    void OnValidate()
    {
        moveSpeed = Mathf.Max(0f, moveSpeed);
        acceleration = Mathf.Max(0f, acceleration);
        deceleration = Mathf.Max(0f, deceleration);
        airAcceleration = Mathf.Max(0f, airAcceleration);
        airDeceleration = Mathf.Max(0f, airDeceleration);
        jumpHeight = Mathf.Max(0f, jumpHeight);
        gravity = Mathf.Max(0f, gravity);
        fallGravityMultiplier = Mathf.Max(0.01f, fallGravityMultiplier);
        shortHopGravityMultiplier = Mathf.Max(1f, shortHopGravityMultiplier);
        maxFallSpeed = Mathf.Max(0f, maxFallSpeed);
        coyoteTime = Mathf.Max(0f, coyoteTime);
        jumpBufferTime = Mathf.Max(0f, jumpBufferTime);
    }

    void OnDrawGizmosSelected()
    {
        if (!Application.isPlaying)
            return;

        Vector3 origin = transform.position;
        Gizmos.color = Color.cyan;     // gravity up
        Gizmos.DrawLine(origin, origin + _gravityUp * 2f);
        Gizmos.color = Color.green;    // body up
        Gizmos.DrawLine(origin, origin + _up * 1.5f);
        if (_grounded)
        {
            Gizmos.color = Color.yellow;   // ground normal
            Gizmos.DrawLine(origin, origin + _groundNormal);
        }
    }
}
