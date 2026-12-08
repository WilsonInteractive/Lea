using UnityEngine;
using UnityEngine.InputSystem;

public class Movement : MonoBehaviour
{
    [Header("Variables")]
    public float walkSpeed;

    public float jumpHeight;

    public float gravity;

    [Header("References")]
    public InputActionReference walkInput;

    private CharacterController _charCtrl;

    private Vector3 direction;

    // Start is called once before the first execution of Update after the MonoBehaviour is created
    void Start()
    {
        _charCtrl = GetComponent<CharacterController>();
    }

    // Update is called once per frame
    void Update()
    {
        Vector2 _moveInput = walkInput.action.ReadValue<Vector2>();

        float x = _moveInput.x * walkSpeed * Time.deltaTime;
        float y = _moveInput.y * walkSpeed * Time.deltaTime;

        direction = Vector3.right * x + Vector3.forward * y;

        _charCtrl.Move(direction);
    }
}
