using Racoon.VFX;
using UnityEngine;

namespace Racoon.Items
{
    /// <summary>
    /// Destello en estrella que crece y se apaga (explosión de las palomitas, robo del Antifas). Va en su propio objeto
    /// (no en el objeto de red, que se despawnea enseguida). Solo visual, local.
    /// </summary>
    public class ItemFlashFx : MonoBehaviour
    {
        const float Duration = 0.35f;

        FlatPiece piece;
        Vector3 position;
        float age;

        public static void Spawn(Vector3 position, Material flatMaterial, Color color)
        {
            var root = new GameObject("ItemFlash (FX)");
            root.transform.position = position;
            var flash = root.AddComponent<ItemFlashFx>();
            flash.position = position;
            flash.piece = new FlatPiece("Flash", root.transform, FlatMeshes.Burst(Random.Range(0, 999), 9, 0.55f, 0.25f, 0.08f), flatMaterial, 3)
                .Colors(color, Color.white, new Color(0.12f, 0.1f, 0.18f));
            flash.piece.Visible = true;
            flash.Update();
        }

        void Update()
        {
            float t = Mathf.Clamp01(age / Duration);
            piece.Transform.SetPositionAndRotation(position, FlatFx.Billboard());
            piece.Transform.localScale = Vector3.one * Mathf.Lerp(0.4f, 2.2f, FlatFx.OutCubic(t));
            piece.Window(FlatFx.Full, t);
            age += Time.deltaTime;
            if (age >= Duration) Destroy(gameObject);
        }
    }
}
