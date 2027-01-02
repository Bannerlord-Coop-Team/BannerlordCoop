using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Flags = TaleWorlds.MountAndBlade.Agent.MovementControlFlag;

namespace BattleLab;

// Keep the native AI controller so co-op recognizes this actor as locally owned.
/// <summary>The callback only supplies inputs. Weapon handling, collisions and damage stay native.</summary>
internal sealed class FootInput : AgentComponent
{
    private Agent target;
    private float releaseAt;

    public FootInput(Agent agent) : base(agent) { }

    public bool Forward { get; set; }
    public string Intent { get; private set; }

    public void Start(string action, Agent aimAt, float time, float duration)
    {
        if (!float.IsFinite(duration) || duration <= 0)
            throw new InvalidDataException("Combat input requires a positive duration");
        if (!Agent.IsActive() || aimAt == Agent || (action != "block" && aimAt?.IsActive() != true))
            throw new InvalidOperationException("Combat requires an active actor and a distinct active target for attacks");
        if (Intent != null) throw new InvalidOperationException($"Already holding {Intent}");

        var slot = SelectWeapon(action);
        Agent.TryToWieldWeaponInSlot(slot, Agent.WeaponWieldActionType.InstantAfterPickUp, false);
        target = aimAt;
        releaseAt = time + duration;
        Intent = action;
        Tick(time);
    }

    private EquipmentIndex SelectWeapon(string action)
    {
        for (var slot = EquipmentIndex.WeaponItemBeginSlot; slot < EquipmentIndex.NumAllWeaponSlots; slot++)
        {
            var weapon = Agent.Equipment[slot];
            if (weapon.IsEmpty) continue;
            var usage = weapon.CurrentUsageItem;
            if (action == "shoot"
                ? usage.IsRangedWeapon && Agent.Equipment.HasAmmo(slot, out _, out _, out _)
                : usage.IsMeleeWeapon)
                return slot;
        }
        throw new InvalidOperationException($"No suitable weapon or ammunition for {action}");
    }

    public void Tick(float time)
    {
        if (Intent == null) return;
        if (time >= releaseAt || !Agent.IsActive() || target?.IsActive() == false)
        {
            Intent = null;
            target = null;
            return;
        }
        if (target == null) return;
        var direction = Intent == "shoot"
            ? target.GetChestGlobalPosition() - Agent.GetEyeGlobalPosition()
            : target.Position - Agent.Position;
        if (direction.Normalize() > 0) Agent.LookDirection = direction;
    }

    public override void OnAIInputSet(ref Agent.EventControlFlag eventFlag, ref Flags movementFlag,
        ref Vec2 inputVector)
    {
        eventFlag = 0;
        inputVector = Forward ? Vec2.Forward : Vec2.Zero;
        movementFlag = Forward ? Flags.Forward : 0;
        if (Intent != null) movementFlag |= Intent == "block" ? Flags.DefendUp : Flags.AttackUp;
    }
}
