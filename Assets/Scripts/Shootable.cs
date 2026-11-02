using UnityEngine;

// Stage 4B: anything a tank can be ordered to attack and a shell can damage
// (range targets, enemy tanks, and the player's own tanks).
public abstract class Shootable : MonoBehaviour
{
    public abstract bool Destroyed { get; }
    public virtual string DisplayName => name;
    // Where to aim: the body centre, not the ground origin (the Godot run hit the ground with origin aiming).
    public virtual Vector3 AimPoint => transform.position;
    public abstract void ReceiveHit(float damage, Transform source);
}
