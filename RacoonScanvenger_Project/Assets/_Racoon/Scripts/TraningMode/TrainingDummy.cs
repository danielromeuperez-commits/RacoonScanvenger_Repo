using UnityEngine;

public class TrainingDummy : MonoBehaviour
{
    [Header("Referencias")]
    [SerializeField] Transform swingPivot;

    [Header("Tambaleo")]
    [SerializeField, Min(0f)] float hitForce = 300f;
    [SerializeField, Range(0f, 85f)] float maxAngle = 40f;
    [SerializeField, Min(0.1f)] float spring = 45f;
    [SerializeField, Min(0.1f)] float damping = 4f;

    [Header("Golpe cargado")]
    [SerializeField, Min(1f)] float chargedHitMultiplier = 2f;
    [SerializeField, Range(0f, 85f)] float chargedMaxAngle = 65f;

    Vector3 tilt;
    Vector3 velocity;
    Quaternion initialRotation;
    float activeMaxAngle;

    // El autoaim apunta a la base fija, no al modelo que se tambalea.
    public Vector3 AimPosition => swingPivot != null
        ? swingPivot.position : transform.position;

    void Awake()
    {
        activeMaxAngle = maxAngle;
        if (swingPivot != null)
            initialRotation = swingPivot.localRotation;
        else
            Debug.LogWarning("TrainingDummy: falta asignar Swing Pivot.", this);
    }

    void Update()
    {
        if (swingPivot == null) return;

        float dt = Mathf.Min(Time.deltaTime, 0.033f);

        // Tambaleo y recuperación progresiva.
        velocity += (-tilt * spring - velocity * damping) * dt;
        tilt += velocity * dt;

        if (tilt.magnitude > activeMaxAngle)
        {
            Vector3 axis = tilt.normalized;
            tilt = axis * activeMaxAngle;

            // Al alcanzar el límite, quitamos el impulso hacia fuera.
            float outward = Vector3.Dot(velocity, axis);
            if (outward > 0f) velocity -= axis * outward;
        }

        if (tilt.sqrMagnitude < 0.0001f && velocity.sqrMagnitude < 0.0001f)
        {
            tilt = Vector3.zero;
            velocity = Vector3.zero;
            swingPivot.localRotation = initialRotation;
            return;
        }

        swingPivot.localRotation = tilt.sqrMagnitude > 0.000001f
            ? Quaternion.AngleAxis(tilt.magnitude, tilt.normalized) * initialRotation
            : initialRotation;
    }

    // Golpe normal. También sirve para los impactos de objetos.
    public void Hit(Vector3 attackerPosition)
    {
        Hit(attackerPosition, false);
    }

    // Golpe normal o cargado.
    public void Hit(Vector3 attackerPosition, bool charged)
    {
        if (swingPivot == null) return;

        Vector3 direction = AimPosition - attackerPosition;
        direction.y = 0f;
        if (direction.sqrMagnitude < 0.0001f) return;
        direction.Normalize();

        // Inclinarse hacia el lado contrario al atacante.
        Vector3 axis = Vector3.Cross(Vector3.up, direction);
        if (swingPivot.parent != null)
            axis = swingPivot.parent.InverseTransformDirection(axis);

        float force = hitForce * (charged ? chargedHitMultiplier : 1f);
        float angle = charged ? Mathf.Max(maxAngle, chargedMaxAngle) : maxAngle;
        activeMaxAngle = Mathf.Max(angle, tilt.magnitude);

        velocity += axis * force;
        velocity = Vector3.ClampMagnitude(velocity, hitForce * chargedHitMultiplier * 2f);
    }

    [ContextMenu("Test Hit")]
    void TestHit()
    {
        if (Application.isPlaying)
            Hit(AimPosition - transform.forward);
    }

    [ContextMenu("Test Charged Hit")]
    void TestChargedHit()
    {
        if (Application.isPlaying)
            Hit(AimPosition - transform.forward, true);
    }
}
