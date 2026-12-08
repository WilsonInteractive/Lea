using UnityEngine;
using UnityEngine.InputSystem;

// Third person movement on a planet of any shape (Mario Galaxy style).
// Setup: Player needs a Rigidbody + CapsuleCollider. The planet needs a collider (MeshCollider for imported models).
[RequireComponent(typeof(Rigidbody))]
public class SphereMovement : MonoBehaviour
{
    [Header("Variables")]
    public float walkSpeed = 6f;
    public float jumpHeight = 2f;
    public float turnSpeed = 10f;
    public float groundCheckDistance = 1.1f;  // from the player's pivot to just below the feet
    public float surfaceCheckDistance = 2f;   // how far down we look for a surface to stand upright on

    [Header("References")]
    public PlanetGravity planet;
    public Transform cameraTransform;
    public InputActionReference walkInput;
    public InputActionReference jumpInput;

    private Rigidbody _rb;
    private float _verticalSpeed;   // + = moving up, - = falling
    private bool _jumpQueued;

    void Start()
    {
        _rb = GetComponent<Rigidbody>();
        _rb.useGravity = false;      // we do our own gravity
        _rb.freezeRotation = true;   // we do our own rotation
        _rb.interpolation = RigidbodyInterpolation.Interpolate;

        walkInput.action.Enable();
        jumpInput.action.Enable();
    }

    void Update()
    {
        // Read button presses in Update so we never miss one, use them in FixedUpdate.
        if (jumpInput.action.WasPressedThisFrame())
            _jumpQueued = true;
    }

    void FixedUpdate()
    {
        // 1. Which way is up? The surface under our feet if there is one, otherwise away from the planet.
        Vector3 up = planet.GetUp(_rb.position);
        if (Physics.Raycast(_rb.position, -transform.up, out RaycastHit hit, surfaceCheckDistance))
            up = hit.normal;

        // 2. Are we standing on something?
        bool grounded = Physics.Raycast(_rb.position, -up, groundCheckDistance);

        // 3. Turn input into a direction along the ground, relative to the camera.
        Vector2 input = walkInput.action.ReadValue<Vector2>();
        Vector3 camForward = Vector3.ProjectOnPlane(cameraTransform.forward, up).normalized;
        Vector3 camRight = Vector3.ProjectOnPlane(cameraTransform.right, up).normalized;
        Vector3 moveDir = Vector3.ClampMagnitude(camForward * input.y + camRight * input.x, 1f);

        // 4. Gravity and jumping.
        if (grounded && _verticalSpeed < 0f)
            _verticalSpeed = 0f;

        if (grounded && _jumpQueued)
            _verticalSpeed = Mathf.Sqrt(2f * planet.gravity * jumpHeight);
        _jumpQueued = false;

        _verticalSpeed -= planet.gravity * Time.fixedDeltaTime;

        _rb.linearVelocity = moveDir * walkSpeed + up * _verticalSpeed;

        // 5. Stand upright and face the way we're walking (smoothly).
        Vector3 facing = moveDir.sqrMagnitude > 0.01f
            ? moveDir
            : Vector3.ProjectOnPlane(transform.forward, up);

        Quaternion targetRot = Quaternion.LookRotation(facing, up);
        _rb.MoveRotation(Quaternion.Slerp(_rb.rotation, targetRot, turnSpeed * Time.fixedDeltaTime));
    }

    // Draws the ground check in the Scene view: the red line should end just below the feet.
    void OnDrawGizmosSelected()
    {
        Gizmos.color = Color.red;
        Gizmos.DrawLine(transform.position, transform.position - transform.up * groundCheckDistance);
    }
}
