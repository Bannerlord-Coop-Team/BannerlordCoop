using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using WeaponState = TaleWorlds.MountAndBlade.RangedSiegeWeapon.WeaponState;

namespace Missions.Battles;

/// <summary>[Game thread] Shows replicated shots and animations and resumes native simulation on takeover.</summary>
public interface IRangedSiegeWeaponPresentation
{
    /// <summary>[Game thread] Resume a transferred round without replaying a shot or spending another bolt.</summary>
    void ResumeFromState(RangedSiegeWeapon weapon, WeaponState lastState);

    /// <summary>[Game thread] The arm animation a non-simulating client plays when a ranged weapon enters a replicated state.</summary>
    void PlayWeaponStateAnimation(RangedSiegeWeapon rangedWeapon, RangedSiegeWeapon.WeaponState weaponState);

    /// <summary>[Game thread] The release swing a non-simulating client plays when a ranged weapon's shot is replayed.</summary>
    void PlayFireAnimation(RangedSiegeWeapon weapon);

    /// <summary>[Game thread] Any live human puppet no client input drives, which a replayed projectile can be fired by without dealing damage here.</summary>
    Agent FindStandInShooter();
}

/// <inheritdoc cref="IRangedSiegeWeaponPresentation"/>
public class RangedSiegeWeaponPresentation : IRangedSiegeWeaponPresentation
{
    internal static WeaponState GetResumeState(WeaponState lastState, bool isBallista)
    {
        // A ballista waits for a click to reload and spends a bolt on entering Idle.
        if (isBallista)
        {
            return lastState switch
            {
                WeaponState.Idle or WeaponState.WaitingBeforeIdle or WeaponState.LoadingAmmo => lastState,
                WeaponState.WaitingBeforeProjectileLeaving or WeaponState.Shooting or WeaponState.WaitingAfterShooting
                    => WeaponState.WaitingAfterShooting,
                _ => WeaponState.WaitingBeforeReloading
            };
        }

        // The crew has already placed the boulder at WaitingBeforeIdle.
        return lastState switch
        {
            WeaponState.Idle or WeaponState.WaitingBeforeIdle => WeaponState.Idle,
            WeaponState.LoadingAmmo => WeaponState.LoadingAmmo,
            _ => WeaponState.WaitingBeforeReloading
        };
    }

    /// <inheritdoc/>
    public void ResumeFromState(RangedSiegeWeapon weapon, WeaponState lastState)
    {
        // The State setter would replay the transition, including the shot or ammo consumption.
        if (weapon is Ballista ballista) ballista._changeToState = WeaponState.Invalid;
        weapon._state = GetResumeState(lastState, weapon is Ballista);
        weapon.AttackClickWillReload = weapon.State == WeaponState.WaitingAfterShooting;
        weapon._animationTimeElapsed = 0f;
        weapon.ReloaderAgent = null;
        weapon.ReloaderAgentOriginalPoint = null;
        weapon.SetActivationLoadAmmoPoint(weapon.State == WeaponState.LoadingAmmo);
        weapon.Projectile?.SetVisibleSynched(weapon.State is WeaponState.Idle or WeaponState.WaitingBeforeIdle);
    }

    /// <inheritdoc/>
    public void PlayWeaponStateAnimation(RangedSiegeWeapon rangedWeapon, RangedSiegeWeapon.WeaponState weaponState)
    {
        var skeletons = rangedWeapon.SkeletonOwnerObjects;
        if (skeletons == null) return;

        switch (weaponState)
        {
            case RangedSiegeWeapon.WeaponState.Reloading:
            {
                var animations = rangedWeapon.SetUpAnimations;
                for (int i = 0; i < skeletons.Length; i++)
                {
                    if (skeletons[i] == null) continue;
                    if (skeletons[i].GameEntity.IsSkeletonAnimationPaused())
                        skeletons[i].ResumeSkeletonAnimationSynched();
                    else if (animations != null && i < animations.Length && !string.IsNullOrEmpty(animations[i]))
                        skeletons[i].SetAnimationAtChannelSynched(animations[i], 0);
                }
                break;
            }
            case RangedSiegeWeapon.WeaponState.ReloadingPaused:
                foreach (var skeleton in skeletons)
                    skeleton?.PauseSkeletonAnimationSynched();
                break;
        }
    }

    /// <inheritdoc/>
    // Vanilla plays FireAnimations on the machine's skeleton owners when it enters WaitingBeforeProjectileLeaving
    // (RangedSiegeWeapon.OnRangedSiegeWeaponStateChange); a peer never reaches that state, so drive it directly.
    public void PlayFireAnimation(RangedSiegeWeapon weapon)
    {
        var skeletons = weapon.SkeletonOwnerObjects;
        var animations = weapon.FireAnimations;
        if (skeletons == null || animations == null) return;

        for (int i = 0; i < skeletons.Length && i < animations.Length; i++)
        {
            if (skeletons[i] == null || string.IsNullOrEmpty(animations[i])) continue;
            skeletons[i].SetAnimationAtChannelSynched(animations[i], 0);
        }
    }

    /// <inheritdoc/>
    public Agent FindStandInShooter()
    {
        foreach (var agent in Mission.Current.Agents)
        {
            if (agent.IsHuman && agent.IsActive() && agent.Controller == AgentControllerType.None) return agent;
        }

        return null;
    }
}
