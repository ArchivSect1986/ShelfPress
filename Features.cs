namespace ShelfPress
{
    // Which features this build has. Everything is written; the release level decides what's switched on, so the
    // finished work can go out one release at a time. The release script sets Level for each version.
    //   1 = 1.3  update button, log file, fixes          5 = 1.7  Ubisoft Connect
    //   2 = 1.4  recovery data, fill each disc            6 = 1.8  automatic back covers
    //   3 = 1.5  own burner, erase disc, disc status line 7 = 1.9  booklets and age badges
    //   4 = 1.6  EA app                                    8 = 2.0  collection covers
    public static class Features
    {
        public const int Level = 1;

        public static bool RecoveryAndFill { get { return Level >= 2; } }
        public static bool OwnBurner { get { return Level >= 3; } }
        public static bool Ea { get { return Level >= 4; } }
        public static bool Ubisoft { get { return Level >= 5; } }
        public static bool BackCovers { get { return Level >= 6; } }
        public static bool BookletsAndBadges { get { return Level >= 7; } }
        public static bool CollectionCovers { get { return Level >= 8; } }
    }
}
