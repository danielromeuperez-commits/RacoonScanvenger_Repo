using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace Racoon.Items
{
    /// <summary>
    /// Objeto gastado tirado por el suelo (lata de la bebida, extintor vacío). Solo visual y local: cada máquina
    /// suelta su copia con el mismo impulso. Cae con física, y al quedarse quieto se congela y deja de chocar
    /// (no estorba a jugadores ni a la espuma). Como mucho <see cref="MaxOnFloor"/> a la vez: el más viejo desaparece.
    /// </summary>
    public class DiscardedItem : MonoBehaviour
    {
        const int MaxOnFloor = 30;
        const float SettleSpeed = 0.15f, MaxFlightTime = 4f;
        const int IgnoreRaycastLayer = 2;

        static readonly Queue<GameObject> onFloor = new();

        public static void Spawn(ItemData item, Vector3 position, Quaternion rotation, Vector3 toss)
        {
            if (item == null || item.heldVisualPrefab == null) return;
            GameObject visual = Player.PlayerItemHandler.InstantiateVisual(item.heldVisualPrefab);
            var root = new GameObject($"Discarded_{item.name}");
            root.transform.SetPositionAndRotation(position, rotation);
            root.AddComponent<DiscardedItem>().StartCoroutine(Drop(root, visual, toss));

            onFloor.Enqueue(root);
            while (onFloor.Count > MaxOnFloor)
            {
                GameObject old = onFloor.Dequeue();
                if (old != null) Destroy(old);
            }
        }

        // InstantiateVisual quita física y scripts con Destroy (al final del frame): se espera uno antes de montarlo.
        static IEnumerator Drop(GameObject root, GameObject visual, Vector3 toss)
        {
            yield return null;
            if (root == null || visual == null)
            {
                if (visual != null) Destroy(visual.transform.parent.gameObject);
                yield break;
            }

            GameObject holder = visual.transform.parent.gameObject;
            visual.transform.SetParent(root.transform, false);
            visual.transform.localPosition = Vector3.zero;
            visual.transform.localRotation = Quaternion.identity;
            Destroy(holder);
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = IgnoreRaycastLayer;

            Bounds bounds = new(root.transform.position, Vector3.zero);
            bool any = false;
            foreach (Renderer r in root.GetComponentsInChildren<Renderer>())
            {
                if (!any) bounds = r.bounds; else bounds.Encapsulate(r.bounds);
                any = true;
            }
            var box = root.AddComponent<BoxCollider>();
            box.center = root.transform.InverseTransformPoint(bounds.center);
            box.size = any ? Vector3.Max(root.transform.InverseTransformVector(bounds.size).Abs(), Vector3.one * 0.05f)
                           : Vector3.one * 0.2f;

            // Que no choque con los jugadores al caer (salía rebotando contra quien lo tira).
            foreach (var player in FindObjectsByType<Player.PlayerController>(FindObjectsSortMode.None))
                foreach (Collider c in player.GetComponentsInChildren<Collider>())
                    Physics.IgnoreCollision(box, c);

            var body = root.AddComponent<Rigidbody>();
            body.mass = 0.5f;
            body.interpolation = RigidbodyInterpolation.Interpolate;
            body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            body.linearVelocity = toss;
            body.angularVelocity = Random.insideUnitSphere * 8f;

            float time = 0f;
            yield return new WaitForSeconds(0.4f);
            while (body != null && time < MaxFlightTime &&
                   (body.linearVelocity.sqrMagnitude > SettleSpeed * SettleSpeed || body.angularVelocity.sqrMagnitude > 0.5f))
            {
                time += Time.deltaTime;
                yield return null;
            }
            if (body == null) yield break;
            body.isKinematic = true;
            box.enabled = false;
        }
    }

    static class Vector3AbsExtension
    {
        public static Vector3 Abs(this Vector3 v) => new(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));
    }
}
