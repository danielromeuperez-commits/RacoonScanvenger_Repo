using Racoon.Player;
using UnityEngine;

namespace Racoon.VFX
{
    /// <summary>
    /// Muestra sobre el jugador golpeado cuántos golpes lleva del combo («1/3», «2/3») y «¡DERRIBO!» cuando cae, para
    /// que los dos jugadores sepan cuánto falta para tumbarlo. Lo añade <see cref="PlayerController"/> en Awake.
    /// </summary>
    [RequireComponent(typeof(PlayerController))]
    public class HitComboPopup : MonoBehaviour
    {
        [SerializeField] float height = 2.3f;
        [SerializeField] Color lightColor = new(1f, 0.9f, 0.35f);
        [SerializeField] Color lastColor = new(1f, 0.55f, 0.15f);
        [SerializeField] Color heavyColor = new(1f, 0.25f, 0.2f);

        PlayerController player;

        void Awake() => player = GetComponent<PlayerController>();

        void OnEnable()
        {
            if (player == null) player = GetComponent<PlayerController>();
            player.onLightHit.AddListener(OnLightHit);
            player.onHeavyHit.AddListener(OnHeavyHit);
        }

        void OnDisable()
        {
            if (player == null) return;
            player.onLightHit.RemoveListener(OnLightHit);
            player.onHeavyHit.RemoveListener(OnHeavyHit);
        }

        void OnLightHit(PlayerController attacker, int hitNumber)
        {
            int needed = Mathf.Max(1, player.HitsForHeavy);
            bool nextKnocksDown = hitNumber >= needed - 1;
            WorldPopupText.Spawn(transform.position + Vector3.up * height, $"{hitNumber}/{needed}",
                nextKnocksDown ? lastColor : lightColor, nextKnocksDown ? 1.15f : 0.9f, 0.7f, 0.6f, transform);
        }

        void OnHeavyHit(PlayerController attacker)
        {
            WorldPopupText.Spawn(transform.position + Vector3.up * height,
                Racoon.UI.Localization.Loc.T("hud.knockdown"), heavyColor, 1.4f, 1f, 0.9f, transform);
        }
    }
}
