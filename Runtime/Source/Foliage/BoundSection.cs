using System;

namespace Landscape.FoliagePipeline
{
    [Serializable]
    public struct BoundSection : IEquatable<BoundSection>
    {
        public Aabb boundBox;

        public bool Equals(BoundSection target)
        {
            return boundBox.Equals(target.boundBox);
        }

        public override bool Equals(object obj)
        {
            return Equals((BoundSection)obj);
        }

        public override int GetHashCode()
        {
            return boundBox.GetHashCode();
        }
    }
}
