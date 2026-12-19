namespace Momoka.ArchitectureTests.FixtureOne
{
    internal sealed class MutualPeer
    {
        internal FixtureTwo.MutualOther? Other { get; set; }
    }
}

namespace Momoka.ArchitectureTests.FixtureTwo
{
    internal sealed class MutualOther
    {
        internal FixtureOne.MutualPeer? Peer { get; set; }
    }
}

namespace Momoka.ArchitectureTests.FixtureOne
{
    internal sealed class OneWayPeer
    {
        internal FixtureThree.Target? Target { get; set; }
    }
}

namespace Momoka.ArchitectureTests.FixtureThree
{
    internal sealed class Target
    {
        internal int Value { get; set; }
    }
}
