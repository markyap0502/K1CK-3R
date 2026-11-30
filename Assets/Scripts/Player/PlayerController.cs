using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

[RequireComponent(typeof(CharacterController))]
[DisallowMultipleComponent]
public class PlayerController : MonoBehaviour
{
    [Header("Movement")]
    [SerializeField, Min(0f)] private float moveSpeed = 2.5f;
    [SerializeField, Min(0f)] private float sprintSpeed = 7f;
    [SerializeField, Min(0f)] private float acceleration = 18f;
    [SerializeField, Min(0f)] private float deceleration = 25f;
    [SerializeField, Min(0f)] private float rotationSpeed = 720f;
    [SerializeField, Range(0f, 0.2f)] private float sprintInputGracePeriod = 0.08f;
    [SerializeField, Min(0f)] private float jumpHeight = 1.25f;
    [SerializeField] private float gravity = -20f;

    [Header("References")]
    [SerializeField] private Transform cameraTransform;
    [SerializeField] private Animator animator;

    private CharacterController controller;
    private PlayerKick kick;
    private ThirdPersonCamera cameraLook;
    private float horizontalSpeed;
    private Vector3 movementHeading;
    private Vector3 lastInputDirection;
    private float inputGapDuration;
    private bool wasSprinting;
    private float verticalVelocity;
    private float movementDuration;
    private float startDirection;
    private float fallingDuration;
    private readonly Dictionary<int, AnimatorControllerParameterType> animationParameters = new();

    private void Reset()
    {
        controller = GetComponent<CharacterController>();
        controller.height = 1.8f;
        controller.radius = 0.35f;
        controller.center = new Vector3(0f, 0.9f, 0f);
        animator = GetComponentInChildren<Animator>();
        if (Camera.main != null)
            cameraTransform = Camera.main.transform;
    }

    private void Awake()
    {
        controller = GetComponent<CharacterController>();
        kick = GetComponent<PlayerKick>();
        if (cameraTransform == null && Camera.main != null)
            cameraTransform = Camera.main.transform;
        if (cameraTransform != null)
            cameraLook = cameraTransform.GetComponent<ThirdPersonCamera>();

        if (animator == null)
            animator = GetComponentInChildren<Animator>();

        if (animator != null)
        {
            // OnAnimatorMove sends the flying kick's motion through collision handling.
            animator.applyRootMotion = kick != null && animator.gameObject == gameObject;
            foreach (AnimatorControllerParameter parameter in animator.parameters)
                animationParameters[parameter.nameHash] = parameter.type;
        }
    }

    private void Update()
    {
        if (PauseMenuController.GameplayBlocked) return;
        Keyboard keyboard = Keyboard.current;
        Mouse mouse = Mouse.current;
        Vector2 input = Vector2.zero;

        if (keyboard != null)
        {
            input.x = (keyboard.dKey.isPressed ? 1f : 0f) - (keyboard.aKey.isPressed ? 1f : 0f);
            input.y = (keyboard.wKey.isPressed ? 1f : 0f) - (keyboard.sKey.isPressed ? 1f : 0f);
        }

        input = Vector2.ClampMagnitude(input, 1f);
        bool hasMovementInput = input.sqrMagnitude > 0.001f;
        bool sprintHeld = mouse != null && mouse.rightButton.isPressed;

        Vector3 forward = cameraTransform != null ? cameraTransform.forward : transform.forward;
        forward = Vector3.ProjectOnPlane(forward, Vector3.up).normalized;
        if (forward.sqrMagnitude < 0.001f)
            forward = transform.forward;
        Vector3 right = Vector3.Cross(Vector3.up, forward);
        Vector3 direction = forward * input.y + right * input.x;

        if (hasMovementInput)
        {
            lastInputDirection = direction.normalized;
            inputGapDuration = 0f;
        }
        else
        {
            inputGapDuration += Time.deltaTime;
        }

        bool keepSprintMoving = !hasMovementInput && sprintHeld && wasSprinting &&
                                inputGapDuration <= sprintInputGracePeriod;
        bool moving = hasMovementInput || keepSprintMoving;
        bool sprinting = moving && sprintHeld;
        if (moving)
            direction = lastInputDirection;

        bool grounded = controller.isGrounded;
        if (kick != null && kick.isActiveAndEnabled)
            kick.UpdatePowerCharge(controller.velocity, sprintSpeed, grounded);
        bool startedKick = kick != null && kick.isActiveAndEnabled &&
                           kick.TryStartKick(sprinting, grounded, cameraLook != null && cameraLook.ConsumedLeftClick);
        bool kicking = kick != null && kick.IsKicking;
        if (startedKick && kick.IsFlyingKick)
        {
            movementHeading = direction;
            transform.rotation = Quaternion.LookRotation(movementHeading, Vector3.up);
        }

        if (kicking)
        {
            moving = false;
            sprinting = false;
        }

        if (moving && movementDuration == 0f)
            startDirection = Vector3.SignedAngle(transform.forward, direction, Vector3.up);

        if (moving)
        {
            Quaternion targetRotation = Quaternion.LookRotation(direction, Vector3.up);
            if (horizontalSpeed < 0.01f || movementHeading.sqrMagnitude < 0.001f)
                movementHeading = direction;
            else
            {
                Quaternion headingRotation = Quaternion.LookRotation(movementHeading, Vector3.up);
                movementHeading = Quaternion.RotateTowards(headingRotation, targetRotation,
                    rotationSpeed * Time.deltaTime) * Vector3.forward;
            }
            transform.rotation = Quaternion.RotateTowards(transform.rotation, targetRotation,
                rotationSpeed * Time.deltaTime);
        }

        float targetSpeed = moving ? (sprinting ? sprintSpeed : moveSpeed) : 0f;
        float speedChangeRate = targetSpeed > horizontalSpeed ? acceleration : deceleration;
        horizontalSpeed = Mathf.MoveTowards(horizontalSpeed, targetSpeed, speedChangeRate * Time.deltaTime);
        if (kicking)
            horizontalSpeed = 0f;

        if (UsesFlyingKickMotion())
        {
            verticalVelocity = 0f;
        }
        else
        {
            bool jumpPressed = !kicking && keyboard != null && keyboard.spaceKey.wasPressedThisFrame;
            if (grounded && jumpPressed && jumpHeight > 0f && gravity < 0f)
                verticalVelocity = Mathf.Sqrt(-2f * gravity * jumpHeight);
            else if (grounded && verticalVelocity <= 0f)
                verticalVelocity = -2f;
            else
                verticalVelocity += gravity * Time.deltaTime;

            Vector3 velocity = movementHeading * horizontalSpeed + Vector3.up * verticalVelocity;
            CollisionFlags collisions = controller.Move(velocity * Time.deltaTime);
            if ((collisions & CollisionFlags.Above) != 0 && verticalVelocity > 0f)
                verticalVelocity = 0f;
        }

        fallingDuration = controller.isGrounded || verticalVelocity > 0f ? 0f : fallingDuration + Time.deltaTime;

        UpdateAnimator(moving, sprinting);
        movementDuration = moving ? movementDuration + Time.deltaTime : 0f;
        wasSprinting = sprinting;
    }

    internal void ResetMotion()
    {
        horizontalSpeed = 0f;
        movementHeading = Vector3.zero;
        lastInputDirection = Vector3.zero;
        inputGapDuration = 0f;
        wasSprinting = false;
        verticalVelocity = -2f;
        movementDuration = 0f;
        fallingDuration = 0f;
        startDirection = 0f;
        UpdateAnimator(false, false);
        SetBool("IsGrounded", true);
    }

    private bool UsesFlyingKickMotion()
    {
        return kick != null && kick.IsFlyingKick && animator != null &&
               animator.gameObject == gameObject && animator.isActiveAndEnabled;
    }

    private void OnAnimatorMove()
    {
        if (PauseMenuController.GameplayBlocked || !isActiveAndEnabled || !UsesFlyingKickMotion())
            return;

        Vector3 displacement = animator.deltaPosition;
        if (controller.isGrounded && displacement.y <= 0f)
            displacement.y = Mathf.Min(displacement.y, -2f * Time.deltaTime);
        controller.Move(displacement);
    }

    private void UpdateAnimator(bool moving, bool sprinting)
    {
        if (animator == null || animator.runtimeAnimatorController == null)
            return;

        float speed = horizontalSpeed;
        int gait = speed < 0.01f ? 0 : speed < 1.95f ? 1 : speed < 4.75f ? 2 : 3;

        SetFloat("MoveSpeed", speed);
        SetInteger("CurrentGait", gait);
        SetBool("IsWalking", moving && !sprinting && moveSpeed < 1.95f);
        SetBool("IsStopped", !moving && speed < 0.5f);
        SetBool("IsStarting", moving && movementDuration < 0.2f);
        SetBool("MovementInputTapped", moving && movementDuration == 0f);
        SetBool("MovementInputPressed", moving && movementDuration > 0f && movementDuration < 0.15f);
        SetBool("MovementInputHeld", moving && movementDuration >= 0.15f);
        SetFloat("LocomotionStartDirection", startDirection);
        SetBool("IsGrounded", controller.isGrounded);
        SetBool("IsJumping", !controller.isGrounded && verticalVelocity > 0f);
        SetFloat("FallingDuration", fallingDuration);
        SetFloat("IsStrafing", 0f);
        SetFloat("StrafeDirectionX", 0f);
        SetFloat("StrafeDirectionZ", 1f);
        SetFloat("ShuffleDirectionX", 0f);
        SetFloat("ShuffleDirectionZ", 1f);
        SetFloat("ForwardStrafe", 0f);
    }

    private void SetFloat(string parameter, float value)
    {
        int hash = Animator.StringToHash(parameter);
        if (animationParameters.TryGetValue(hash, out var type) && type == AnimatorControllerParameterType.Float)
            animator.SetFloat(hash, value);
    }

    private void SetBool(string parameter, bool value)
    {
        int hash = Animator.StringToHash(parameter);
        if (animationParameters.TryGetValue(hash, out var type) && type == AnimatorControllerParameterType.Bool)
            animator.SetBool(hash, value);
    }

    private void SetInteger(string parameter, int value)
    {
        int hash = Animator.StringToHash(parameter);
        if (animationParameters.TryGetValue(hash, out var type) && type == AnimatorControllerParameterType.Int)
            animator.SetInteger(hash, value);
    }
}
