using System;
using System.Collections.Generic;
using Racoon.Items;
using Unity.Netcode;
using UnityEngine;

namespace Racoon.Player
{
    /// <summary>
    /// Inventario estilo Mario Kart. El SERVIDOR es la autoridad: solo él añade, quita o cambia
    /// el objeto equipado. Los clientes leen el estado replicado (NetworkList / NetworkVariable).
    /// </summary>
    public class PlayerInventory : NetworkBehaviour
    {
        public const int NoSlot = -1;

        [SerializeField] ItemDatabase database;
        [SerializeField, Min(1)] int maxItems = 2;
        [Tooltip("Si no llevas nada equipado y coges un objeto, se equipa solo.")]
        [SerializeField] bool autoEquipOnPickup = true;
        [Tooltip("Al gastar el objeto equipado, equipa el siguiente automáticamente.")]
        [SerializeField] bool autoEquipNextAfterUse = true;

        // Ids (índices en ItemDatabase) de los objetos que lleva el jugador.
        NetworkList<int> items;
        // Posición en 'items' del objeto equipado, o NoSlot si va con las manos vacías.
        readonly NetworkVariable<int> equippedSlot = new(NoSlot);
        // Quien enseña una ruleta (HUDController, ItemUIController) dice aquí si sigue girando.
        readonly List<Func<bool>> rouletteChecks = new();

        /// <summary>Se lanza en todos los clientes cuando cambia el objeto equipado (null = manos vacías).</summary>
        public event Action<ItemData> EquippedItemChanged;
        /// <summary>Se lanza en todos los clientes cuando cambia el contenido del inventario.</summary>
        public event Action InventoryChanged;

        /// <summary>
        /// Se lanza cuando entra un nuevo objeto al inventario.
        /// Devuelve el slot en el que se ha añadido y el ItemData correspondiente.
        /// Lo utilizaremos para iniciar la ruleta de la UI en el hueco correcto.
        /// </summary>
        public event Action<int, ItemData> ItemAdded;

        public ItemDatabase Database => database;
        public int Count => items.Count;
        public int MaxItems => maxItems;
        public bool IsFull => items.Count >= maxItems;
        public int EquippedSlot => equippedSlot.Value;
        public bool HasEquipped => equippedSlot.Value >= 0 && equippedSlot.Value < items.Count;
        public ItemData EquippedItem => HasEquipped ? database.Get(items[equippedSlot.Value]) : null;

        /// <summary>
        /// ¿Tiene efecto pulsar "cambiar objeto"? Equipa si vas con las manos vacías y tienes algo,
        /// o pasa al siguiente si tienes más de uno. Nunca desequipa el único objeto que llevas.
        /// </summary>
        public bool CanSwitch => HasEquipped ? items.Count > 1 : items.Count > 0;

        /// <summary>
        /// Hay un objeto recién cogido sin descubrir en la ruleta. Solo vale en esta máquina (la ruleta es visual y
        /// cada una la salta cuando quiere), así que no va en <see cref="CanSwitch"/>, que también lee el servidor.
        /// Sin ninguna UI de ruleta, siempre false.
        /// </summary>
        public bool IsRouletteSpinning => rouletteChecks.Exists(check => check());

        /// <summary>Hay algún HUD enseñando la ruleta de este jugador.</summary>
        public bool HasRouletteChecks => rouletteChecks.Count > 0;

        public void AddRouletteCheck(Func<bool> check) => rouletteChecks.Add(check);
        public void RemoveRouletteCheck(Func<bool> check) => rouletteChecks.Remove(check);

        /// <summary>¿Ya lleva este objeto? (no se repiten objetos en el inventario).</summary>
        public bool Contains(ItemData item)
        {
            int id = database != null && item != null ? database.GetId(item) : -1;
            return id >= 0 && items.Contains(id);
        }

        public ItemData GetItemAt(int slot) => slot >= 0 && slot < items.Count ? database.Get(items[slot]) : null;

        void Awake()
        {
            // Las NetworkList deben crearse en Awake (no en la declaración).
            items = new NetworkList<int>();
        }

        public override void OnNetworkSpawn()
        {
            items.OnListChanged += OnItemsChanged;
            equippedSlot.OnValueChanged += OnEquippedSlotChanged;
            NotifyChanged();

            // Si hay un ItemUIManager (UI antigua), registramos este inventario para que se conecte
            // con la interfaz de su jugador. Es opcional: el HUD (HUDController) lee el inventario por su cuenta.
            ItemUIManager uiManager = FindFirstObjectByType<ItemUIManager>();

            if (uiManager != null)
            {
                uiManager.RegisterPlayer(this);
            }
        }

        public override void OnNetworkDespawn()
        {
            items.OnListChanged -= OnItemsChanged;
            equippedSlot.OnValueChanged -= OnEquippedSlotChanged;

            // Quitamos este inventario del gestor de UI cuando
            // el jugador abandona o desaparece de la partida.
            ItemUIManager uiManager = FindFirstObjectByType<ItemUIManager>();

            if (uiManager != null)
            {
                uiManager.UnregisterPlayer(this);
            }
        }

        void OnItemsChanged(NetworkListEvent<int> changeEvent)
        {
            // Si se ha añadido un objeto, avisamos también de qué objeto es
            // y del slot en el que ha entrado. Esto permite que la UI sepa
            // si debe hacer la ruleta en el cuadrado grande o en el pequeño.
            if (changeEvent.Type == NetworkListEvent<int>.EventType.Add ||
                changeEvent.Type == NetworkListEvent<int>.EventType.Insert)
            {
                ItemData addedItem = database.Get(changeEvent.Value);

                if (addedItem != null)
                {
                    ItemAdded?.Invoke(changeEvent.Index, addedItem);
                }
            }

            NotifyChanged();
        }

        void OnEquippedSlotChanged(int _, int __) => NotifyChanged();

        void NotifyChanged()
        {
            // Lista y slot pueden llegar en el mismo tick y disparar dos callbacks seguidos;
            // siempre leemos el estado actual, así el último aviso es el correcto.
            InventoryChanged?.Invoke();
            EquippedItemChanged?.Invoke(EquippedItem);
        }

        // ---------------- Solo servidor ----------------

        public bool ServerTryAddItem(ItemData item)
        {
            if (!IsServer || IsFull) return false;

            int id = database.GetId(item);
            if (id < 0)
            {
                Debug.LogWarning($"{item} no está en la ItemDatabase", this);
                return false;
            }

            // Sin repetidos: cada jugador lleva como mucho uno de cada.
            if (items.Contains(id)) return false;

            items.Add(id);
            if (autoEquipOnPickup && !HasEquipped) equippedSlot.Value = items.Count - 1;
            return true;
        }

        public bool ServerTrySwitch()
        {
            if (!IsServer || !CanSwitch) return false;
            equippedSlot.Value = HasEquipped ? (equippedSlot.Value + 1) % items.Count : 0;
            return true;
        }

        /// <summary>
        /// Quita <paramref name="item"/> del inventario esté donde esté (equipado o no). Si era el equipado, equipa el
        /// siguiente como al gastarlo. false si no lo llevaba. Lo usan las palomitas al pasar de mano o explotar.
        /// </summary>
        public bool ServerRemoveItem(ItemData item)
        {
            if (!IsServer || item == null) return false;

            int id = database.GetId(item);
            int slot = id >= 0 ? items.IndexOf(id) : -1;
            if (slot < 0) return false;

            int equipped = equippedSlot.Value;
            items.RemoveAt(slot);

            if (items.Count == 0) equippedSlot.Value = NoSlot;
            else if (equipped == slot) equippedSlot.Value = autoEquipNextAfterUse ? slot % items.Count : NoSlot;
            else if (equipped > slot) equippedSlot.Value = equipped - 1;
            return true;
        }

        /// <summary>Quita el objeto equipado del inventario y lo devuelve (null si no había).</summary>
        public ItemData ServerConsumeEquipped()
        {
            if (!IsServer || !HasEquipped) return null;

            int slot = equippedSlot.Value;
            ItemData item = database.Get(items[slot]);
            items.RemoveAt(slot);
            equippedSlot.Value = autoEquipNextAfterUse && items.Count > 0 ? slot % items.Count : NoSlot;
            return item;
        }
    }
}