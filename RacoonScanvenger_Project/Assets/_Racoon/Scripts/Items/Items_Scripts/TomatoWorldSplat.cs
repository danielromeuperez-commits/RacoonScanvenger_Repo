using Racoon.VFX;
using UnityEngine;

namespace Racoon.Items
{
    /// <summary>Mancha del tomate en el escenario: aparece con un pop, espera y se encoge. Solo visual, local.</summary>
    public class TomatoWorldSplat : MonoBehaviour
    {
        Transform piece;
        float radius, hold, age;

        public void Play(Transform target, float size, float holdTime)
        {
            piece = target;
            radius = size;
            hold = holdTime;
            piece.localScale = Vector3.zero;
        }

        void Update()
        {
            if (piece == null) { Destroy(gameObject); return; }
            age += Time.deltaTime;
            const float pop = 0.15f, shrink = 0.5f;
            float scale = age < pop ? FlatFx.OutBack(age / pop, 2.2f)
                : age < pop + hold ? 1f
                : 1f - Mathf.Clamp01((age - pop - hold) / shrink);
            piece.localScale = Vector3.one * radius * scale;
            if (age >= pop + hold + shrink) Destroy(gameObject);
        }
    }
}
