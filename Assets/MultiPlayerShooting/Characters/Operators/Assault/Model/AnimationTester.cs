
using UnityEngine;

public class AnimationTester : MonoBehaviour
{
    [SerializeField] private Animator animator;

    private static readonly int AimHash =
        Animator.StringToHash("aim");

    private static readonly int FireHash =
        Animator.StringToHash("fire");

    private static readonly int ReloadHash =
        Animator.StringToHash("Reload");

    private void Start()
    {
        Invoke(nameof(StartAiming), 2f);
        Invoke(nameof(TestFire), 5f);
        Invoke(nameof(TestReload), 8f);
    }

    public void SetAim(bool aiming)
    {
        animator.SetBool(AimHash, aiming);
    }

    public void StartAiming()
    {
        SetAim(true);
    }

    public void StopAiming()
    {
        SetAim(false);
    }

    public void TestFire()
    {
        animator.SetTrigger(FireHash);
    }

    public void TestReload()
    {
        animator.SetTrigger(ReloadHash);
    }
}
