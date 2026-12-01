using UnityEngine;

public class TrainingDummy : MonoBehaviour
{

    [Header("Referencias")]
    [SerializeField] Transform swingPivot;

    [Header("Impacto")]
    [SerializeField] float hitForce = 250f;
    [SerializeField] float maxAngle = 35f;

    [Header("Movimineto")]
    [SerializeField] float spring = 60f;
    [SerializeField] float damping = 5f;

    Vector3 tilt;
    Vector3 velocity;

    Quaternion initialRotation;

    void Awake()
    {
        initialRotation = swingPivot.localRotation;
    }

    void Update()
    {
        float dt = Mathf.Min(Time.deltaTime, 0.033f);

        //Simulación del movimiento de un muelle.

        velocity += (-tilt * spring - velocity * damping) * dt;
        tilt += velocity * dt;

        tilt = Vector3.ClampMagnitude(tilt, maxAngle);

        // Inclinamos la cápsula sin desplazarla.
        swingPivot.localRotation =
            Quaternion.Euler(tilt) * initialRotation;
    }

    //==========================================
    //RECIBIR GOLPE
    //==========================================

    public void Hit(Vector3 attackerPosition)
    {
        Vector3 direction = transform.position - attackerPosition;

        direction.y = 0f;
        direction.Normalize();

        Vector3 axis = Vector3.Cross(Vector3.up, direction);

        axis = swingPivot.parent.InverseTransformDirection(axis);

        velocity += axis * hitForce;
    }

    [ContextMenu("Test Hit")]
    void TestHit()
    {
        Hit(transform.position - transform.forward);
    }
}