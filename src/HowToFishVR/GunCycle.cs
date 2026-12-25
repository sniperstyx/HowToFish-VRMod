namespace HowToFishVR;

/// <summary>
/// Ammunition bookkeeping for one manually reloaded gun. Has no Unity types on purpose: every rule about
/// what is in the magazine, what is in the chamber and when the gun may fire lives here and nowhere else.
/// </summary>
public sealed class GunCycle
{
    public enum GunKind
    {
        /// <summary>Detachable magazine plus a slide, charging handle or bolt.</summary>
        Magazine,

        /// <summary>Hinged barrels that take loose shells (the shotgun).</summary>
        BreakAction
    }

    public GunKind Kind { get; }

    /// <summary>The action stays open after the last shot (pistol slide, sniper bolt, forward SMG bolt).</summary>
    public bool StaysOpenWhenEmpty { get; }

    /// <summary>False when the model has nothing to rack, in which case a fresh magazine chambers itself.</summary>
    public bool HasAction { get; }

    public int Capacity { get; private set; }
    public bool MagIn { get; private set; } = true;
    public bool Chambered { get; private set; }

    /// <summary>Rounds in the magazine, not counting the chambered one. For a break action: live shells in the barrels.</summary>
    public int Reserve { get; private set; }

    /// <summary>Slide or bolt out of battery, or barrels hinged open. The gun cannot fire like this.</summary>
    public bool ActionOpen { get; private set; }

    public GunCycle(GunKind kind, int capacity, bool staysOpenWhenEmpty, bool hasAction, int ammo)
    {
        Kind = kind;
        Capacity = capacity < 1 ? 1 : capacity;
        StaysOpenWhenEmpty = staysOpenWhenEmpty;
        HasAction = hasAction;
        SyncFromAmmo(ammo);
    }

    /// <summary>What the game's own ammo counter should read. Zero whenever pulling the trigger must do nothing.</summary>
    public int LiveAmmo
    {
        get
        {
            if (ActionOpen) return 0;
            if (Kind == GunKind.BreakAction) return Reserve;
            return Chambered ? 1 + (MagIn ? Reserve : 0) : 0;
        }
    }

    public bool IsFull => LiveAmmo >= Capacity;

    /// <summary>A loaded magazine is seated but nothing is chambered yet.</summary>
    public bool NeedsRack => Kind == GunKind.Magazine && MagIn && !Chambered && Reserve > 0;

    public int MissingShells => Kind == GunKind.BreakAction ? Capacity - Reserve : 0;

    /// <summary>
    /// Adopts an ammo count that came from outside: picking the gun up, a shot, leaving automatic mode, or a magazine upgrade.
    /// </summary>
    public void SyncFromAmmo(int ammo)
    {
        if (ammo < 0) ammo = 0;
        if (ammo > Capacity) ammo = Capacity;

        if (Kind == GunKind.BreakAction)
        {
            Reserve = ammo;
            ActionOpen = false;
            return;
        }

        Chambered = ammo > 0;
        Reserve = ammo > 0 ? ammo - 1 : 0;
        if (ammo > 1) MagIn = true;
        ActionOpen = ammo == 0 && StaysOpenWhenEmpty;
    }

    /// <summary>Catches ammo changes the reload code did not make itself, such as shots.</summary>
    public void SyncFromAmmoIfChanged(int ammo)
    {
        if (ammo != LiveAmmo) SyncFromAmmo(ammo);
    }

    public void SetCapacity(int capacity)
    {
        Capacity = capacity < 1 ? 1 : capacity;
    }

    /// <summary>Takes the magazine out and returns how many rounds were left in it.</summary>
    public int RemoveMagazine()
    {
        if (Kind != GunKind.Magazine || !MagIn) return 0;
        int left = Reserve;
        MagIn = false;
        Reserve = 0;
        return left;
    }

    public bool InsertMagazine(int rounds)
    {
        if (Kind != GunKind.Magazine || MagIn) return false;
        MagIn = true;
        int room = Chambered ? Capacity - 1 : Capacity;
        Reserve = rounds < room ? rounds : room;
        if (Reserve < 0) Reserve = 0;

        if (!HasAction && !Chambered)
        {
            ChamberFromMagazine();
            ActionOpen = false;
        }
        return true;
    }

    /// <summary>The slide or bolt reached its rear stop. Returns true if a live round was thrown out.</summary>
    public bool PullActionOpen()
    {
        ActionOpen = true;
        if (!Chambered) return false;
        Chambered = false;
        return true;
    }

    /// <summary>
    /// The action came home. Returns true if a round went into the chamber. A gun that locks open on empty stays open.
    /// </summary>
    public bool CloseAction()
    {
        if (ChamberFromMagazine())
        {
            ActionOpen = false;
            return true;
        }
        ActionOpen = !Chambered && MagIn && StaysOpenWhenEmpty;
        return false;
    }

    private bool ChamberFromMagazine()
    {
        if (Chambered || !MagIn || Reserve <= 0) return false;
        Chambered = true;
        Reserve--;
        return true;
    }

    /// <summary>Opens the barrels. Live shells stay put; returns how many spent ones fall out.</summary>
    public int OpenBarrels()
    {
        if (Kind != GunKind.BreakAction || ActionOpen) return 0;
        ActionOpen = true;
        return Capacity - Reserve;
    }

    public void InsertShells(int count)
    {
        if (Kind != GunKind.BreakAction || !ActionOpen || count <= 0) return;
        Reserve = Reserve + count > Capacity ? Capacity : Reserve + count;
    }

    public void CloseBarrels()
    {
        if (Kind == GunKind.BreakAction) ActionOpen = false;
    }
}
