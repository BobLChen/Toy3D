#include <PxPhysicsAPI.h>
#include <algorithm>
#include <type_traits>
#include <cstdint>
#include <mutex>
#include <new>
#include <vector>

#if defined(_WIN32)
#define API extern "C" __declspec(dllexport)
#else
#define API extern "C" __attribute__((visibility("default")))
#endif

using namespace physx;

API uint32_t pxVersion() noexcept { return PX_PHYSICS_VERSION; }

namespace
{
    // Only blittable values cross the boundary. All objects belong to the scene or the SDK.
    struct Pose { PxVec3 position; PxQuat rotation; };
    struct State { Pose pose; PxVec3 linear, angular; };
    struct Forces { PxVec3 force, torque, impulse, angularImpulse; };
    struct Definition
    {
        PxVec3 center, dimensions;
        float friction, sliding, restitution, mass, linearDamping, angularDamping;
        uint32_t shape, motion, flags, layer, mask;
    };
    struct Contact { uint32_t first, second, flags; PxVec3 point, normal, impulse; };
    struct Hit { uint32_t id; float distance; PxVec3 point, normal; };
    struct MotionRay { PxVec3 origin, direction; float distance; uint32_t count; Hit hits[3]; };
    static_assert(sizeof(MotionRay) == 128);
    static_assert(sizeof(Pose) == 28 && sizeof(State) == 52 && sizeof(Definition) == 68);
    static_assert(sizeof(Forces) == 48 && sizeof(Contact) == 48 && sizeof(Hit) == 32);

    constexpr uint32_t Trigger = 1, DisableGravity = 2, Continuous = 4;
    constexpr uint32_t Kinematic = 2;
    constexpr uint32_t Enter = 1, Sensor = 2;

    // PhysX allows a single foundation per process. Independent documents share only the SDK.
    std::mutex gate;
    PxDefaultAllocator allocator;
    PxDefaultErrorCallback errors;
    PxFoundation* foundation = nullptr;
    PxPhysics* physics = nullptr;
    unsigned users = 0;

    void shutdown()
    {
        if (physics) { PxCloseExtensions(); physics->release(); physics = nullptr; }
        if (foundation) { foundation->release(); foundation = nullptr; }
    }

    uint32_t id(const PxActor* actor)
    {
        return static_cast<uint32_t>(reinterpret_cast<uintptr_t>(actor->userData));
    }

    PxFilterFlags filter(PxFilterObjectAttributes a, PxFilterData fa, PxFilterObjectAttributes b, PxFilterData fb,
                         PxPairFlags& flags, const void*, PxU32)
    {
        if (!(fa.word0 & fb.word1) || !(fb.word0 & fa.word1)) return PxFilterFlag::eSUPPRESS;
        if (PxFilterObjectIsTrigger(a) || PxFilterObjectIsTrigger(b))
            flags = PxPairFlag::eTRIGGER_DEFAULT;
        else
            flags = PxPairFlag::eCONTACT_DEFAULT | PxPairFlag::eDETECT_CCD_CONTACT |
                PxPairFlag::eNOTIFY_TOUCH_FOUND | PxPairFlag::eNOTIFY_TOUCH_LOST | PxPairFlag::eNOTIFY_CONTACT_POINTS;
        return PxFilterFlag::eDEFAULT;
    }

    struct World final : PxSimulationEventCallback
    {
        PxDefaultCpuDispatcher* dispatcher = nullptr;
        PxScene* scene = nullptr;
        std::vector<Contact> events;
        std::vector<PxJoint*> joints;
        std::vector<PxBase*> meshes;
        bool failed = false;

        ~World() override
        {
            if (scene)
            {
                for (auto* joint : joints) joint->release();
                PxActor* actor;
                while (scene->getActors(PxActorTypeFlag::eRIGID_STATIC | PxActorTypeFlag::eRIGID_DYNAMIC, &actor, 1))
                    actor->release();
                for (auto* mesh : meshes) mesh->release();
                scene->release();
            }
            if (dispatcher) dispatcher->release();
        }

        // Events are consumed on the engine thread, only after fetchResults has returned.
        void record(const Contact& contact) noexcept
        {
            try { events.push_back(contact); }
            catch (...) { failed = true; }
        }

        void onContact(const PxContactPairHeader& header, const PxContactPair* pairs, PxU32 count) override
        {
            if (header.flags & (PxContactPairHeaderFlag::eREMOVED_ACTOR_0 | PxContactPairHeaderFlag::eREMOVED_ACTOR_1)) return;
            for (PxU32 i = 0; i < count; ++i)
            {
                const auto& pair = pairs[i];
                if (pair.flags & (PxContactPairFlag::eREMOVED_SHAPE_0 | PxContactPairFlag::eREMOVED_SHAPE_1)) continue;
                Contact contact{id(header.actors[0]), id(header.actors[1]), 0, PxVec3(0), PxVec3(0), PxVec3(0)};
                if (pair.events & PxPairFlag::eNOTIFY_TOUCH_FOUND)
                {
                    contact.flags = Enter;
                    // contactCount is PxU8. Sum the solver impulses across the manifold.
                    PxContactPairPoint points[256];
                    const PxU32 n = pair.extractContacts(points, 256);
                    if (n) { contact.point = points[0].position; contact.normal = points[0].normal; }
                    for (PxU32 p = 0; p < n; ++p) contact.impulse += points[p].impulse;
                    record(contact);
                }
                if (pair.events & PxPairFlag::eNOTIFY_TOUCH_LOST)
                    record({contact.first, contact.second, 0, PxVec3(0), PxVec3(0), PxVec3(0)});
            }
        }

        void onTrigger(PxTriggerPair* pairs, PxU32 count) override
        {
            for (PxU32 i = 0; i < count; ++i)
            {
                const auto& pair = pairs[i];
                if (pair.flags & (PxTriggerPairFlag::eREMOVED_SHAPE_TRIGGER | PxTriggerPairFlag::eREMOVED_SHAPE_OTHER)) continue;
                const bool enter = pair.status == PxPairFlag::eNOTIFY_TOUCH_FOUND;
                record({id(pair.triggerActor), id(pair.otherActor), enter ? Sensor | Enter : Sensor, PxVec3(0), PxVec3(0), PxVec3(0)});
            }
        }

        void onConstraintBreak(PxConstraintInfo*, PxU32) override {}
        void onWake(PxActor**, PxU32) override {}
        void onSleep(PxActor**, PxU32) override {}
        void onAdvance(const PxRigidBody* const*, const PxTransform*, PxU32) override {}
    };
}

API World* pxCreate(const PxVec3& gravity) noexcept
{
    std::lock_guard<std::mutex> lock(gate);
    if (!physics)
    {
        foundation = PxCreateFoundation(PX_PHYSICS_VERSION, allocator, errors);
        if (!foundation) return nullptr;
        physics = PxCreatePhysics(PX_PHYSICS_VERSION, *foundation, PxTolerancesScale());
        if (!physics || !PxInitExtensions(*physics, nullptr)) { shutdown(); return nullptr; }
    }
    auto* world = new (std::nothrow) World();
    if (world)
    {
        world->dispatcher = PxDefaultCpuDispatcherCreate(2);
        PxSceneDesc desc(physics->getTolerancesScale());
        desc.gravity = gravity;
        desc.cpuDispatcher = world->dispatcher;
        desc.filterShader = filter;
        desc.simulationEventCallback = world;
        desc.flags |= PxSceneFlag::eENABLE_CCD;
        if (desc.isValid()) world->scene = physics->createScene(desc);
    }
    if (!world || !world->scene)
    {
        delete world;
        if (!users) shutdown();
        return nullptr;
    }
    ++users;
    return world;
}

API void pxDestroy(World* world) noexcept
{
    std::lock_guard<std::mutex> lock(gate);
    delete world;
    if (!--users) shutdown();
}

API void pxGravity(World* world, const PxVec3& gravity) noexcept { world->scene->setGravity(gravity); }

// The managed mesh lease lives through cooking only. PhysX copies the geometry into its own acceleration structure.
API PxBase* pxCook(World* world, uint32_t shape, const void* vertices, uint32_t count, uint32_t stride,
                   const uint32_t* indices, uint32_t indexCount) noexcept
{
    if (!vertices || !indices || count < 3 || stride != 32 || indexCount < 3 || indexCount % 3) return nullptr;
    for (uint32_t i = 0; i < indexCount; i++) if (indices[i] >= count) return nullptr;
    const PxCookingParams params(physics->getTolerancesScale());
    auto& insert = physics->getPhysicsInsertionCallback();
    PxBase* mesh = nullptr;
    if (shape == 3)
    {
        PxTriangleMeshDesc desc;
        desc.points.data = vertices;
        desc.points.count = count;
        desc.points.stride = stride;
        desc.triangles.data = indices;
        desc.triangles.count = indexCount / 3;
        desc.triangles.stride = sizeof(uint32_t) * 3;
        if (desc.isValid()) mesh = PxCreateTriangleMesh(params, desc, insert);
    }
    else if (shape == 4 && count >= 4)
    {
        PxConvexMeshDesc desc;
        desc.points.data = vertices;
        desc.points.count = count;
        desc.points.stride = stride;
        desc.flags = PxConvexFlag::eCOMPUTE_CONVEX | PxConvexFlag::eCHECK_ZERO_AREA_TRIANGLES;
        if (desc.isValid()) mesh = PxCreateConvexMesh(params, desc, insert);
    }
    if (!mesh) return nullptr;
    try { world->meshes.push_back(mesh); }
    catch (...) { mesh->release(); return nullptr; }
    return mesh;
}

API void pxForgetMesh(World* world, PxBase* mesh) noexcept
{
    auto it = std::find(world->meshes.begin(), world->meshes.end(), mesh);
    if (it == world->meshes.end()) return;
    mesh->release();
    *it = world->meshes.back();
    world->meshes.pop_back();
}

API PxRigidActor* pxAdd(World* world, uint32_t key, const Definition& d, const State& state, PxBase* mesh, PxVec3& localMassCenter) noexcept
{
    const PxTransform pose(state.pose.position, state.pose.rotation);
    if (!pose.isValid() || !key) return nullptr;
    auto* material = physics->createMaterial(d.friction, d.sliding, d.restitution);
    if (!material) return nullptr;
    PxShapeFlags flags = PxShapeFlag::eSCENE_QUERY_SHAPE;
    flags |= (d.flags & Trigger) ? PxShapeFlag::eTRIGGER_SHAPE : PxShapeFlag::eSIMULATION_SHAPE;
    PxShape* shape = nullptr;
    PxTransform local(d.center);
    switch (d.shape)
    {
        case 0: shape = physics->createShape(PxBoxGeometry(d.dimensions), *material, true, flags); break;
        case 1: shape = physics->createShape(PxSphereGeometry(d.dimensions.x), *material, true, flags); break;
        case 2:
            local.q = PxQuat(PxHalfPi, PxVec3(0, 0, 1)); // Toy3D capsules run along local Y.
            shape = physics->createShape(PxCapsuleGeometry(d.dimensions.x, d.dimensions.y), *material, true, flags);
            break;
        case 3:
            if (mesh && !d.motion && !(d.flags & Trigger) && mesh->is<PxTriangleMesh>())
                shape = physics->createShape(PxTriangleMeshGeometry(static_cast<PxTriangleMesh*>(mesh),
                    PxMeshScale(d.dimensions), PxMeshGeometryFlag::eDOUBLE_SIDED), *material, true, flags);
            break;
        case 4:
            if (mesh && mesh->is<PxConvexMesh>())
                shape = physics->createShape(PxConvexMeshGeometry(static_cast<PxConvexMesh*>(mesh),
                    PxMeshScale(d.dimensions)), *material, true, flags);
            break;
    }
    material->release();
    if (!shape) return nullptr;
    shape->setLocalPose(local);
    shape->setSimulationFilterData(PxFilterData(d.layer, d.mask, 0, 0));
    // Scene queries match any shared bit. Word 0 includes triggers, word 1 is solid-only.
    shape->setQueryFilterData(PxFilterData(d.layer, (d.flags & Trigger) ? 0 : d.layer, 0, 0));
    PxRigidDynamic* body = d.motion ? physics->createRigidDynamic(pose) : nullptr;
    PxRigidActor* actor = body;
    if (!d.motion) actor = physics->createRigidStatic(pose);
    const bool attached = actor && actor->attachShape(*shape);
    shape->release();
    if (!attached) { if (actor) actor->release(); return nullptr; }
    actor->userData = reinterpret_cast<void*>(static_cast<uintptr_t>(key));
    if (body)
    {
        if (!PxRigidBodyExt::setMassAndUpdateInertia(*body, d.mass, nullptr, true))
        {
            body->release();
            return nullptr;
        }
        localMassCenter = body->getCMassLocalPose().p;
        body->setLinearDamping(d.linearDamping);
        body->setAngularDamping(d.angularDamping);
        body->setActorFlag(PxActorFlag::eDISABLE_GRAVITY, (d.flags & DisableGravity) != 0);
        if (d.motion == Kinematic) body->setRigidBodyFlag(PxRigidBodyFlag::eKINEMATIC, true);
        else
        {
            if (d.flags & Continuous) body->setRigidBodyFlag(PxRigidBodyFlag::eENABLE_CCD, true);
            body->setLinearVelocity(state.linear);
            body->setAngularVelocity(state.angular);
        }
    }
    if (!world->scene->addActor(*actor)) { actor->release(); return nullptr; }
    return actor;
}

API void pxRemove(PxRigidActor* actor) noexcept { actor->release(); }

API void pxMove(PxRigidActor* actor, const Pose& pose, uint32_t motion) noexcept
{
    const PxTransform target(pose.position, pose.rotation);
    if (motion == Kinematic) static_cast<PxRigidDynamic*>(actor)->setKinematicTarget(target);
    else actor->setGlobalPose(target);
}

API void pxWake(PxRigidDynamic* body) noexcept { body->wakeUp(); }

API void pxVelocity(PxRigidDynamic* body, const State& state) noexcept
{
    body->setLinearVelocity(state.linear);
    body->setAngularVelocity(state.angular);
}

API void pxApply(PxRigidDynamic* body, const Forces& f) noexcept
{
    if (!f.force.isZero()) body->addForce(f.force);
    if (!f.torque.isZero()) body->addTorque(f.torque);
    if (!f.impulse.isZero()) body->addForce(f.impulse, PxForceMode::eIMPULSE);
    if (!f.angularImpulse.isZero()) body->addTorque(f.angularImpulse, PxForceMode::eIMPULSE);
}

API int pxStep(World* world, float seconds) noexcept
{
    world->events.clear();
    PxU32 error = 0;
    if (!world->scene->simulate(seconds) || !world->scene->fetchResults(true, &error) || error || world->failed)
        return -1;
    return static_cast<int>(world->events.size());
}

API int pxRead(PxRigidDynamic* body, State& state) noexcept
{
    const auto pose = body->getGlobalPose();
    state = {{pose.p, pose.q}, body->getLinearVelocity(), body->getAngularVelocity()};
    return body->isSleeping() ? 1 : 0;
}

API void pxContactEvent(World* world, int index, Contact& contact) noexcept
{
    if (index >= 0 && static_cast<size_t>(index) < world->events.size()) contact = world->events[index];
}

// Copy one complete page before returning to managed code. Nothing borrows the event vector.
API int pxContactEvents(World* world, int first, Contact* contacts, int count) noexcept
{
    if (!world || !contacts || first < 0 || count <= 0 || count > 64 ||
        static_cast<size_t>(first) + count > world->events.size()) return 0;
    std::copy_n(world->events.data() + first, count, contacts);
    return count;
}

API int pxRaycast(World* world, const PxVec3& origin, const PxVec3& direction, float distance, uint32_t mask, Hit& hit) noexcept
{
    PxRaycastBuffer result;
    const PxQueryFilterData data(PxFilterData(mask, 0, 0, 0), PxQueryFlag::eSTATIC | PxQueryFlag::eDYNAMIC);
    if (!world->scene->raycast(origin, direction, distance, result, PxHitFlag::eDEFAULT, data) || !result.hasBlock) return 0;
    const auto& block = result.block;
    hit = {id(block.actor), block.distance, block.position, block.normal};
    return 1;
}

namespace
{
    struct ExcludeActors final : PxQueryFilterCallback
    {
        uint32_t first, second;

        ExcludeActors(uint32_t a, uint32_t b) : first(a), second(b) {}

        PxQueryHitType::Enum preFilter(const PxFilterData&, const PxShape*, const PxRigidActor* actor, PxHitFlags&) override
        {
            const auto value = id(actor);
            return value == first || value == second ? PxQueryHitType::eNONE : PxQueryHitType::eBLOCK;
        }

        PxQueryHitType::Enum postFilter(const PxFilterData&, const PxQueryHit&, const PxShape*, const PxRigidActor*) override
        {
            return PxQueryHitType::eBLOCK;
        }
    };

    template<typename T>
    struct Hits final : PxHitCallback<T>
    {
        T batch[32];
        Hit* output;
        uint32_t used = 0, capacity;
        Hits(Hit* buffer, uint32_t size) : PxHitCallback<T>(batch, 32), output(buffer), capacity(size) {}
        PxAgain processTouches(const T* hits, PxU32 count) override
        {
            for (PxU32 i = 0; i < count && used + i < capacity; i++)
            {
                const T& h = hits[i];
                if constexpr (std::is_same_v<T, PxOverlapHit>)
                    output[used + i] = {id(h.actor), 0, PxVec3(0), PxVec3(0)};
                else
                    output[used + i] = {id(h.actor), h.distance, h.position, h.normal};
            }
            // Count touches past the end without writing them. A dense query
            // can then resize once and replay with space for the entire set.
            used += count;
            return true;
        }
    };
}

// Actor IDs are nonzero. Leave mutable trigger and activation checks to the caller.
API uint32_t pxRaycastAny(World* world, const PxVec3& origin, const PxVec3& direction, float distance,
                         uint32_t mask, uint32_t first, uint32_t second) noexcept
{
    PxRaycastBuffer result;
    ExcludeActors excluded(first, second);
    PxQueryFilterData data(PxFilterData(mask, 0, 0, 0),
        PxQueryFlag::eSTATIC | PxQueryFlag::eDYNAMIC | PxQueryFlag::eANY_HIT);
    if (first || second) data.flags |= PxQueryFlag::ePREFILTER;
    if (!world->scene->raycast(origin, direction, distance, result, PxHitFlag::eDEFAULT, data, &excluded) || !result.hasBlock)
        return 0;
    return id(result.block.actor);
}

// A saturated first page is an unordered sample. A live sample bounds the
// subsequent complete ray without assuming any traversal order.
API int pxRaycastPage(World* world, const PxVec3& origin, const PxVec3& direction, float distance,
                      uint32_t mask, Hit* hits, uint32_t capacity) noexcept
{
    constexpr uint32_t pageSize = 16;
    if (!world || !hits || capacity < pageSize) return -1;
    const PxQueryFilterData data(PxFilterData(mask, 0, 0, 0),
        PxQueryFlag::eSTATIC | PxQueryFlag::eDYNAMIC | PxQueryFlag::eNO_BLOCK);
    PxRaycastBufferN<pageSize> result;
    world->scene->raycast(origin, direction, distance, result, PxHitFlag::eDEFAULT, data);
    for (uint32_t i = 0; i < result.nbTouches; i++)
    {
        const auto& h = result.hits[i];
        hits[i] = {id(h.actor), h.distance, h.position, h.normal};
    }
    return result.nbTouches;
}

// Keep up to three candidates per segment. Filtering uses live managed state.
// An overflow count tells the caller to replay just that segment in full.
API int pxCastBatch(World* world, MotionRay* rays, uint32_t count, uint32_t mask,
                    float radius, uint32_t triggers, PxRigidActor* only) noexcept
{
    if (!world || !rays || count > 32 || !(radius >= 0 && PxIsFinite(radius))) return 0;
    const PxSphereGeometry sphere(radius);
    // A complete overlap with one eligible shape lets us test that shape
    // first. The cache is borrowed for this synchronous batch only.
    PxQueryCache cache;
    if (only && only->getShapes(&cache.shape, 1) != 1) return 0;
    cache.actor = only;
    const PxQueryFilterData data(triggers ? PxFilterData(mask, 0, 0, 0) : PxFilterData(0, mask, 0, 0),
        PxQueryFlag::eSTATIC | PxQueryFlag::eDYNAMIC | (cache.actor ? PxQueryFlag::eANY_HIT : PxQueryFlag::eNO_BLOCK));
    for (uint32_t i = 0; i < count; i++)
    {
        auto& ray = rays[i];
        ray.count = 0;
        if (ray.distance == 0) continue;
        if (cache.actor)
        {
            auto accept = [&](const auto& result)
            {
                if (!result.hasBlock || result.block.actor != only) return;
                const auto& h = result.block;
                ray.hits[0] = {id(only), h.distance, h.position, h.normal};
                ray.count = 1;
            };
            if (radius == 0)
            {
                PxRaycastBuffer result;
                world->scene->raycast(ray.origin, ray.direction, ray.distance, result, PxHitFlag::eDEFAULT, data, nullptr, &cache);
                accept(result);
            }
            else
            {
                PxSweepBuffer result;
                world->scene->sweep(sphere, PxTransform(ray.origin), ray.direction, ray.distance, result, PxHitFlag::eDEFAULT, data, nullptr, &cache);
                accept(result);
            }
        }
        else if (radius == 0)
        {
            Hits<PxRaycastHit> result(ray.hits, 3);
            world->scene->raycast(ray.origin, ray.direction, ray.distance, result, PxHitFlag::eDEFAULT, data);
            ray.count = result.used;
        }
        else
        {
            Hits<PxSweepHit> result(ray.hits, 3);
            world->scene->sweep(sphere, PxTransform(ray.origin), ray.direction, ray.distance, result, PxHitFlag::eDEFAULT, data);
            ray.count = result.used;
        }
    }
    return 1;
}

API int pxRaycastBatch(World* world, MotionRay* rays, uint32_t count, uint32_t mask) noexcept
{
    return pxCastBatch(world, rays, count, mask, 0, 1, nullptr);
}

// One shape per actor. Returns the hit count even when only the first capacity hits fit.
static int query(World* world, const Pose& pose, uint32_t shape, const PxVec3& dimensions, const PxVec3& direction,
                 float distance, const PxFilterData& layers, Hit* hits, uint32_t capacity) noexcept
{
    const PxQueryFilterData data(layers,
        PxQueryFlag::eSTATIC | PxQueryFlag::eDYNAMIC | PxQueryFlag::eNO_BLOCK);
    if (shape == 3)
    {
        Hits<PxRaycastHit> result(hits, capacity);
        world->scene->raycast(pose.position, direction, distance, result, PxHitFlag::eDEFAULT, data);
        return result.used;
    }
    PxTransform transform(pose.position, pose.rotation);
    PxGeometryHolder geometry;
    switch (shape)
    {
        case 0: geometry.storeAny(PxBoxGeometry(dimensions)); break;
        case 1: geometry.storeAny(PxSphereGeometry(dimensions.x)); break;
        case 2:
            geometry.storeAny(PxCapsuleGeometry(dimensions.x, dimensions.y));
            transform.q = transform.q * PxQuat(PxHalfPi, PxVec3(0, 0, 1));
            break;
        default: return -1;
    }
    if (distance > 0)
    {
        Hits<PxSweepHit> result(hits, capacity);
        world->scene->sweep(geometry.any(), transform, direction, distance, result, PxHitFlag::eDEFAULT, data);
        return result.used;
    }
    Hits<PxOverlapHit> result(hits, capacity);
    world->scene->overlap(geometry.any(), transform, result, data);
    return result.used;
}

API int pxQuery(World* world, const Pose& pose, uint32_t shape, const PxVec3& dimensions, const PxVec3& direction,
                float distance, uint32_t mask, Hit* hits, uint32_t capacity) noexcept
{
    return query(world, pose, shape, dimensions, direction, distance, PxFilterData(mask, 0, 0, 0), hits, capacity);
}

API int pxQuerySolids(World* world, const Pose& pose, uint32_t shape, const PxVec3& dimensions, const PxVec3& direction,
                      float distance, uint32_t mask, Hit* hits, uint32_t capacity) noexcept
{
    return query(world, pose, shape, dimensions, direction, distance, PxFilterData(0, mask, 0, 0), hits, capacity);
}

namespace
{
    struct JointData
    {
        Pose first, second;
        uint32_t kind, flags;
        float minimum, maximum, stiffness, damping, speed, torque, breakForce, breakTorque;
    };
    static_assert(sizeof(JointData) == 96);
}

API PxJoint* pxConnect(World* world, PxRigidActor* first, PxRigidActor* second, const JointData& d) noexcept
{
    const PxTransform a(d.first.position, d.first.rotation), b(d.second.position, d.second.rotation);
    PxJoint* joint = nullptr;
    switch (d.kind)
    {
        case 0: joint = PxFixedJointCreate(*physics, first, a, second, b); break;
        case 1: joint = PxSphericalJointCreate(*physics, first, a, second, b); break;
        case 2:
            if (auto* hinge = PxRevoluteJointCreate(*physics, first, a, second, b))
            {
                if (d.flags & 1)
                {
                    hinge->setLimit(PxJointAngularLimitPair(d.minimum, d.maximum));
                    hinge->setRevoluteJointFlag(PxRevoluteJointFlag::eLIMIT_ENABLED, true);
                }
                if (d.torque > 0)
                {
                    hinge->setDriveForceLimit(d.torque);
                    hinge->setDriveVelocity(d.speed);
                    hinge->setRevoluteJointFlag(PxRevoluteJointFlag::eDRIVE_ENABLED, true);
                }
                joint = hinge;
            }
            break;
        case 3:
            if (auto* slider = PxPrismaticJointCreate(*physics, first, a, second, b))
            {
                if (d.flags & 1)
                {
                    slider->setLimit(PxJointLinearLimitPair(physics->getTolerancesScale(), d.minimum, d.maximum));
                    slider->setPrismaticJointFlag(PxPrismaticJointFlag::eLIMIT_ENABLED, true);
                }
                joint = slider;
            }
            break;
        case 4:
            if (auto* spring = PxDistanceJointCreate(*physics, first, a, second, b))
            {
                spring->setMinDistance(d.minimum);
                spring->setMaxDistance(d.maximum);
                spring->setStiffness(d.stiffness);
                spring->setDamping(d.damping);
                spring->setDistanceJointFlag(PxDistanceJointFlag::eMIN_DISTANCE_ENABLED, true);
                spring->setDistanceJointFlag(PxDistanceJointFlag::eMAX_DISTANCE_ENABLED, true);
                spring->setDistanceJointFlag(PxDistanceJointFlag::eSPRING_ENABLED, d.stiffness > 0);
                joint = spring;
            }
            break;
    }
    if (!joint) return nullptr;
    joint->setConstraintFlag(PxConstraintFlag::eCOLLISION_ENABLED, (d.flags & 2) != 0);
    joint->setBreakForce(d.breakForce > 0 ? d.breakForce : PX_MAX_F32, d.breakTorque > 0 ? d.breakTorque : PX_MAX_F32);
    try { world->joints.push_back(joint); }
    catch (...) { joint->release(); return nullptr; }
    return joint;
}

API int pxBroken(PxJoint* joint) noexcept { return joint->getConstraintFlags().isSet(PxConstraintFlag::eBROKEN); }

API void pxDisconnect(World* world, PxJoint* joint) noexcept
{
    auto it = std::find(world->joints.begin(), world->joints.end(), joint);
    if (it == world->joints.end()) return;
    joint->release();
    *it = world->joints.back();
    world->joints.pop_back();
}
