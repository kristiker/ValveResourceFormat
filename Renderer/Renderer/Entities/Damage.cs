namespace ValveResourceFormat.Renderer.Entities;

/// <summary>
/// The kinds of damage a prop's <c>prop_data</c> scales separately with its <c>dmg.*</c> keys.
/// </summary>
public enum DamageType
{
    /// <summary>Unscaled damage, such as a <c>RemoveHealth</c> input.</summary>
    Generic,

    /// <summary>Gunfire, scaled by <c>dmg.bullets</c>.</summary>
    Bullet,

    /// <summary>Melee, scaled by <c>dmg.club</c>.</summary>
    Club,

    /// <summary>Blasts, scaled by <c>dmg.explosive</c>.</summary>
    Explosive,

    /// <summary>Physics impacts, from falling or being struck. Not scaled.</summary>
    Crush,

    /// <summary>Fire. Not scaled.</summary>
    Burn,
}

/// <summary>Which part of a character a hit landed on, the group ids its hitboxes carry.</summary>
public enum HitGroup
{
#pragma warning disable CS1591
    Generic = 0,
    Head = 1,
    Chest = 2,
    Stomach = 3,
    LeftArm = 4,
    RightArm = 5,
    LeftLeg = 6,
    RightLeg = 7,
    Neck = 8,
#pragma warning restore CS1591
}

/// <summary>A hit to be dealt to an entity.</summary>
/// <param name="Amount">Damage before the target's own scaling.</param>
/// <param name="Type">What kind of damage it is.</param>
/// <param name="Attacker">Who dealt it, for the outputs it fires.</param>
/// <param name="Direction">Which way the hit travelled, for the effects a break sprays; zero when unknown.</param>
/// <param name="HitGroup">The body part it landed on, for a target with hitboxes.</param>
/// <param name="Position">Where it landed, or <see langword="null"/> for damage with no point of impact.</param>
public readonly record struct DamageInfo(float Amount, DamageType Type, BaseEntity? Attacker = null, Vector3 Direction = default,
    HitGroup HitGroup = HitGroup.Generic, Vector3? Position = null);

/// <summary>Something that has health and can be hurt.</summary>
public interface IDamageable
{
    /// <summary>Deals damage to the entity, which may break or kill it.</summary>
    void TakeDamage(in DamageInfo info);
}
