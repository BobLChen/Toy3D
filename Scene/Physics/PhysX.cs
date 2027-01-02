using Microsoft.Win32.SafeHandles;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]

namespace Toy3D.Scenes;

// The module owns all actor handles. No SDK handles or callback delegates enter scene files.
internal static class PhysX
{
    private const string Library = "Toy3D.PhysX";
    internal const uint Version = 0x05090100;
    internal enum Motion { Static, Dynamic, Kinematic }
    [Flags] internal enum Options { None = 0, Trigger = 1, DisableGravity = 2, Continuous = 4 }
    [Flags] internal enum Notification { Enter = 1, Trigger = 2 }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Pose(Vector3 Position, Quaternion Rotation);

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct State(Pose Pose, Vector3 Linear, Vector3 Angular);

    [StructLayout(LayoutKind.Sequential)]
    internal struct Forces
    {
        public Vector3 Force, Torque, Impulse, AngularImpulse;
        public readonly bool Any => Force != default || Torque != default || Impulse != default || AngularImpulse != default;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Definition(Vector3 Center, Vector3 Dimensions, float StaticFriction, float DynamicFriction,
        float Restitution, float Mass, float LinearDamping, float AngularDamping, ColliderShape Shape, Motion Motion,
        Options Flags, uint Layer, int Mask);

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Contact(uint First, uint Second, Notification Flags, Vector3 Point, Vector3 Normal, Vector3 Impulse);

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Hit(uint Id, float Distance, Vector3 Point, Vector3 Normal);

    internal const int ContactPageSize = 64;
    internal const int RayBatchSize = 32;
    internal const int LocalHits = 3;

    [InlineArray(LocalHits)]
    internal struct RayHits { private Hit _first; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MotionRay
    {
        internal Vector3 Origin, Direction;
        internal float Distance;
        internal int Count;
        internal RayHits Hits;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct JointData(Pose First, Pose Second, JointKind Kind, uint Flags, float Minimum,
        float Maximum, float Stiffness, float Damping, float Speed, float Torque, float BreakForce, float BreakTorque);

    internal sealed class World : SafeHandleZeroOrMinusOneIsInvalid
    {
        public World() : base(true) { }
        protected override bool ReleaseHandle()
        {
            pxDestroy(handle);
            return true;
        }
    }

    // Always copy into a bounded caller-owned span. Older bridges only export the scalar call.
    internal static void ReadContacts(World world, int first, Span<Contact> contacts, ref bool legacy)
    {
        if (first < 0 || first > int.MaxValue - contacts.Length) throw new ArgumentOutOfRangeException(nameof(first));
        if (contacts.Length > ContactPageSize) throw new ArgumentOutOfRangeException(nameof(contacts));
        if (contacts.IsEmpty) return;
        if (!legacy)
        {
            try
            {
                if (pxContactEvents(world, first, ref contacts[0], contacts.Length) != contacts.Length)
                    throw new InvalidOperationException("Incomplete PhysX contact page.");
                return;
            }
            catch (EntryPointNotFoundException) { legacy = true; }
        }
        for (int i = 0; i < contacts.Length; i++)
            pxContactEvent(world, first + i, out contacts[i]);
    }

    [DllImport(Library)] internal static extern uint pxVersion();
    [DllImport(Library)] internal static extern World pxCreate(in Vector3 gravity);
    [DllImport(Library)] private static extern void pxDestroy(nint world);
    [DllImport(Library)] internal static extern void pxGravity(World world, in Vector3 gravity);
    [DllImport(Library)] internal static extern nint pxCook(World world, ColliderShape shape, [In] Assets.Vertex[] vertices,
        int count, int stride, [In] uint[] indices, int indexCount);
    [DllImport(Library)] internal static extern void pxForgetMesh(World world, nint mesh);
    [DllImport(Library)] internal static extern nint pxAdd(World world, uint id, in Definition definition, in State state, nint mesh,
        out Vector3 localMassCenter);
    [DllImport(Library)] internal static extern void pxRemove(nint actor);
    [DllImport(Library)] internal static extern void pxMove(nint actor, in Pose pose, Motion motion);
    [DllImport(Library)] internal static extern void pxWake(nint actor);
    [DllImport(Library)] internal static extern void pxVelocity(nint actor, in State state);
    [DllImport(Library)] internal static extern void pxApply(nint actor, in Forces forces);
    [DllImport(Library)] internal static extern int pxStep(World world, float seconds);
    [DllImport(Library)] internal static extern int pxRead(nint actor, out State state);
    [DllImport(Library)] private static extern void pxContactEvent(World world, int index, out Contact contact);
    [DllImport(Library)] private static extern int pxContactEvents(World world, int first, ref Contact contacts, int count);
    [DllImport(Library)] internal static extern nint pxConnect(World world, nint a, nint b, in JointData data);
    [DllImport(Library)] internal static extern int pxBroken(nint joint);
    [DllImport(Library)] internal static extern void pxDisconnect(World world, nint joint);
    [DllImport(Library)] internal static extern int pxQuery(World world, in Pose pose, int shape, in Vector3 dimensions,
        in Vector3 direction, float distance, int mask, [Out] Hit[] hits, int capacity);
    [DllImport(Library)] internal static extern int pxQuerySolids(World world, in Pose pose, int shape, in Vector3 dimensions,
        in Vector3 direction, float distance, int mask, [Out] Hit[] hits, int capacity);
    [DllImport(Library)] internal static extern int pxRaycastPage(World world, in Vector3 origin, in Vector3 direction,
        float distance, int mask, ref Hit hits, int capacity);
    [DllImport(Library)] internal static extern int pxCastBatch(World world, ref MotionRay first, int count, int mask,
        float radius, int triggers, nint only);
    [DllImport(Library)] internal static extern uint pxRaycastAny(World world, in Vector3 origin, in Vector3 direction,
        float distance, int mask, uint first, uint second);
    [DllImport(Library)] internal static extern int pxRaycast(World world, in Vector3 origin, in Vector3 direction,
        float distance, int mask, out Hit hit);
}
