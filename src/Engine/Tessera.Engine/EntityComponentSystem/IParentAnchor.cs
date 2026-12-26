using System.Numerics;

namespace Tessera.EntityComponentSystem;

/// <summary>A component that puts its object somewhere on the parent instead of at the parent's middle, such as in the hand of a 3D character.</summary>
public interface IParentAnchor
{
    /// <summary>From the place on the parent to the parent's own space. Asked very often, so it has to be quick.</summary>
    Matrix4x4 PlaceOn(GameObject parent);
}
