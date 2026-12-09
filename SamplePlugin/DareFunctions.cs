namespace SamplePlugin
{
    /// <summary>
    /// Decides which LOCK FUNCTIONS a dare uses while it is running. These are always enforced.
    ///
    ///   Freeze        - cannot move (keyboard, controller, mouse run, auto-run)
    ///   Teleport      - cannot use Teleport or Return
    ///   House exit    - cannot leave the house through the door
    ///   Force walk    - can only walk, never run
    ///
    /// To change which dares use which function, edit GetLocks() below.
    /// </summary>
    public static class DareFunctions
    {
        public static LockFlags GetLocks(Configuration cfg, DareDef d)
        {
            var f = LockFlags.None;

            // Stationary Lock dares: frozen in place, and no teleporting away from the spot.
            if (d.Type == DareType.StationaryLock)
                f |= LockFlags.Movement | LockFlags.Teleport;

            // Indoor dares and House Arrest dares: the door will not open.
            if (d.RequiredLocation == DareLocation.HousingIndoorOnly || d.Type == DareType.HouseArrest)
                f |= LockFlags.HouseExit | LockFlags.Teleport;

            // City and housing-yard dares: no Teleport or Return until the dare is over.
            if (d.RequiredLocation == DareLocation.CityOnly || d.RequiredLocation == DareLocation.HousingYardOnly)
                f |= LockFlags.Teleport;

            // Walk Only dares: you can only walk.
            if (d.Type == DareType.WalkOnly)
                f |= LockFlags.ForceWalk;

            return f;
        }
    }
}
