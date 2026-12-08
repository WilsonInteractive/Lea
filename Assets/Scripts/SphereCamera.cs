using UnityEngine;
using UnityEngine.InputSystem;

// Third person orbit camera that follows the player's "up" around the planet.
// Put this on the Main Camera (not parented to the player).
public class SphereCamera : MonoBehaviour
{
    [Header("Variables")]
    public float distance = 8f;
    public float height = 2f;
    public float lookSensitivity = 0.15f;
    public float minPitch = -20f;
    public float maxPitch = 60f;
    public float upSmoothing = 5f;   // how fast the camera tilts to match the player

    [Header("References")]
    public Transform target;
    public InputActionReference lookInput;

    private Vector3 _up;
    private Vector3 _forward;
    private float _pitch = 15f;

    void Start()
    {
        _up = target.up;
        _forward = target.forward;
        lookInput.action.Enable();
    }

    void LateUpdate()
    {
        // 1. Smoothly tilt our "up" toward the player's up.
        _up = Vector3.Slerp(_up, target.up, upSmoothing * Time.deltaTime).normalized;

        // 2. Keep our forward flat against the planet surface.
        _forward = Vector3.ProjectOnPlane(_forward, _up).normalized;

        // 3. Mouse / right stick: yaw spins around up, pitch tilts up/down.
        Vector2 look = lookInput.action.ReadValue<Vector2>() * lookSensitivity;
        _forward = Quaternion.AngleAxis(look.x, _up) * _forward;
        _pitch = Mathf.Clamp(_pitch - look.y, minPitch, maxPitch);

        // 4. Build rotation and place the camera behind the player.
        Quaternion rot = Quaternion.LookRotation(_forward, _up) * Quaternion.Euler(_pitch, 0f, 0f);
        Vector3 pivot = target.position + _up * height;

        transform.position = pivot - rot * Vector3.forward * distance;
        transform.rotation = rot;
    }
}
