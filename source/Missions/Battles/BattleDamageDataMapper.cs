using GameInterface.Services.ItemObjects;
using GameInterface.Services.ObjectManager;
using Missions.Messages;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

/// <summary>Converts routed damage between engine structs and the owned network representation.</summary>
public interface IBattleDamageDataMapper
{
    BattleDamageData Pack(in Blow blow, in AttackCollisionData collisionData);
    bool TryResolve(
        BattleDamageData damageData,
        out Blow blow,
        out AttackCollisionData collisionData);
    /// <summary>Names a missile by its item's object-manager id and usage; the id is null when the item has none.</summary>
    void PackMissileWeapon(MissionWeapon weapon, out string itemId, out int usageIndex);
    /// <summary>The missile's weapon usage, or null for a hit with no missile id or one that can't be resolved.</summary>
    WeaponComponentData ResolveMissileWeapon(string itemId, int usageIndex);
}

/// <summary>Maps routed-damage engine structs to a versioned, field-owned wire representation.</summary>
public class BattleDamageDataMapper : IBattleDamageDataMapper
{
    private readonly IObjectManager objectManager;
    private readonly IWeaponUsageResolver weaponUsageResolver;

    public BattleDamageDataMapper(IObjectManager objectManager, IWeaponUsageResolver weaponUsageResolver)
    {
        this.objectManager = objectManager;
        this.weaponUsageResolver = weaponUsageResolver;
    }

    public void PackMissileWeapon(MissionWeapon weapon, out string itemId, out int usageIndex)
    {
        objectManager.TryGetIdWithLogging(weapon.Item, out itemId);
        usageIndex = weapon.CurrentUsageIndex;
    }

    // Melee hits carry no missile id, and the sender already logged a missile it couldn't name.
    public WeaponComponentData ResolveMissileWeapon(string itemId, int usageIndex)
    {
        if (string.IsNullOrEmpty(itemId))
            return null;

        return weaponUsageResolver.TryResolveWeaponUsage(itemId, usageIndex, out WeaponComponentData weapon)
            ? weapon
            : null;
    }

    public BattleDamageData Pack(in Blow blow, in AttackCollisionData collisionData)
    {
        return new BattleDamageData(
            new BattleBlowData(blow),
            new BattleCollisionData(collisionData));
    }

    public bool TryResolve(
        BattleDamageData damageData,
        out Blow blow,
        out AttackCollisionData collisionData)
    {
        blow = default;
        collisionData = default;
        if (damageData == null ||
            damageData.Version != BattleDamageData.CurrentVersion ||
            damageData.Blow == null ||
            damageData.Collision == null)
        {
            return false;
        }

        BattleBlowData blowData = damageData.Blow;
        blow = new Blow(blowData.OwnerId)
        {
            WeaponRecord = new BlowWeaponRecord
            {
                StartingPosition = blowData.WeaponStartingPosition,
                CurrentPosition = blowData.WeaponCurrentPosition,
                Velocity = blowData.WeaponVelocity,
                ItemFlags = blowData.ItemFlags,
                WeaponFlags = blowData.WeaponFlags,
                WeaponClass = blowData.WeaponClass,
                BoneNoToAttach = blowData.WeaponBoneNoToAttach,
                AffectorWeaponSlotOrMissileIndex = blowData.AffectorWeaponSlotOrMissileIndex,
                Weight = blowData.WeaponWeight,
                _isMissile = blowData.IsMissile,
                _isMaterialMetal = blowData.IsMaterialMetal,
            },
            GlobalPosition = blowData.GlobalPosition,
            Direction = blowData.Direction,
            SwingDirection = blowData.SwingDirection,
            InflictedDamage = blowData.InflictedDamage,
            SelfInflictedDamage = blowData.SelfInflictedDamage,
            BaseMagnitude = blowData.BaseMagnitude,
            DefenderStunPeriod = blowData.DefenderStunPeriod,
            AttackerStunPeriod = blowData.AttackerStunPeriod,
            AbsorbedByArmor = blowData.AbsorbedByArmor,
            MovementSpeedDamageModifier = blowData.MovementSpeedDamageModifier,
            StrikeType = blowData.StrikeType,
            AttackType = blowData.AttackType,
            BlowFlag = blowData.BlowFlag,
            BoneIndex = blowData.BoneIndex,
            VictimBodyPart = blowData.VictimBodyPart,
            DamageType = blowData.DamageType,
            NoIgnore = blowData.NoIgnore,
            DamageCalculated = blowData.DamageCalculated,
            IsFallDamage = blowData.IsFallDamage,
            DamagedPercentage = blowData.DamagedPercentage,
        };

        BattleCollisionData collision = damageData.Collision;
        collisionData = new AttackCollisionData(
            collision.AttackBlockedWithShield,
            collision.CorrectSideShieldBlock,
            collision.IsAlternativeAttack,
            collision.IsColliderAgent,
            collision.CollidedWithShieldOnBack,
            collision.IsMissile,
            collision.MissileBlockedWithWeapon,
            collision.MissileHasPhysics,
            collision.EntityExists,
            collision.ThrustTipHit,
            collision.MissileGoneUnderWater,
            collision.MissileGoneOutOfBorder,
            collision.CollidedWithLastBoneSegment,
            collision.CollisionResult,
            collision.AffectorWeaponSlotOrMissileIndex,
            collision.StrikeType,
            collision.DamageType,
            collision.CollisionBoneIndex,
            collision.VictimHitBodyPart,
            collision.AttackBoneIndex,
            collision.AttackDirection,
            collision.PhysicsMaterialIndex,
            collision.CollisionHitResultFlags,
            collision.AttackProgress,
            collision.CollisionDistanceOnWeapon,
            collision.AttackerStunPeriod,
            collision.DefenderStunPeriod,
            collision.MissileTotalDamage,
            collision.MissileStartingBaseSpeed,
            collision.ChargeVelocity,
            collision.FallSpeed,
            collision.WeaponRotUp,
            collision.WeaponBlowDir,
            collision.CollisionGlobalPosition,
            collision.MissileVelocity,
            collision.MissileStartingPosition,
            collision.VictimAgentCurVelocity,
            collision.CollisionGlobalNormal,
            collision.LastBoneSegmentRotUp,
            collision.LastBoneSegmentSwingDir)
        {
            BaseMagnitude = collision.BaseMagnitude,
            MovementSpeedDamageModifier = collision.MovementSpeedDamageModifier,
            AbsorbedByArmor = collision.AbsorbedByArmor,
            InflictedDamage = collision.InflictedDamage,
            SelfInflictedDamage = collision.SelfInflictedDamage,
            IsShieldBroken = collision.IsShieldBroken,
            IsSneakAttack = collision.IsSneakAttack,
        };
        return true;
    }
}
