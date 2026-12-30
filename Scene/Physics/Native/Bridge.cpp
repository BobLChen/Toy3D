#include <PxPhysicsAPI.h>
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
    struct Contact { uint32_t first, second, flags; PxVec3 point, normal; };
    struct Hit { uint32_t id; float distance; PxVec3 point, normal; };
    static_assert(sizeof(Pose) == 28 && sizeof(State) == 52 && sizeof(Definition) == 68);
    static_assert(sizeof(Forces) == 48 && sizeof(Contact) == 36 && sizeof(Hit) == 32);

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
        bool failed = false;

        ~World() override
        {
            if (scene)
            {
                PxActor* actor;
                while (scene->getActors(PxActorTypeFlag::eRIGID_STATIC | PxActorTypeFlag::eRIGID_DYNAMIC, &actor, 1))
                    actor->release();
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
                Contact contact{id(header.actors[0]), id(header.actors[1]), 0, PxVec3(0), PxVec3(0)};
                if (pair.events & PxPairFlag::eNOTIFY_TOUCH_FOUND)
                {
                    contact.flags = Enter;
                    PxContactPairPoint point;
                    if (pair.extractContacts(&point, 1)) { contact.point = point.position; contact.normal = point.normal; }
                    record(contact);
                }
                if (pair.events & PxPairFlag::eNOTIFY_TOUCH_LOST)
                    record({contact.first, contact.second, 0, PxVec3(0), PxVec3(0)});
            }
        }

        void onTrigger(PxTriggerPair* pairs, PxU32 count) override
        {
            for (PxU32 i = 0; i < count; ++i)
            {
                const auto& pair = pairs[i];
                if (pair.flags & (PxTriggerPairFlag::eREMOVED_SHAPE_TRIGGER | PxTriggerPairFlag::eREMOVED_SHAPE_OTHER)) continue;
                const bool enter = pair.status == PxPairFlag::eNOTIFY_TOUCH_FOUND;
                record({id(pair.triggerActor), id(pair.otherActor), enter ? Sensor | Enter : Sensor, PxVec3(0), PxVec3(0)});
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

API PxRigidActor* pxAdd(World* world, uint32_t key, const Definition& d, const State& state) noexcept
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
    }
    material->release();
    if (!shape) return nullptr;
    shape->setLocalPose(local);
    shape->setSimulationFilterData(PxFilterData(d.layer, d.mask, 0, 0));
    shape->setQueryFilterData(PxFilterData(d.layer, 0, 0, 0));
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

API void pxEvent(World* world, int index, Contact& contact) noexcept
{
    if (index >= 0 && static_cast<size_t>(index) < world->events.size()) contact = world->events[index];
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
