cmake_minimum_required(VERSION 3.24)
project(Toy3DPhysX LANGUAGES C CXX)
include(FetchContent)

# NVIDIA PhysX SDK 5.9.1. Pin the source and verify it before running its CMake scripts.
set(PX_GENERATE_GPU_PROJECTS OFF CACHE BOOL "")
set(PX_GENERATE_STATIC_LIBRARIES ON CACHE BOOL "")
# MSVC /fp:fast can produce non-finite poses for fast sphere/box sweeps (see the CCD test).
set(PX_FLOAT_POINT_PRECISE_MATH ON CACHE BOOL "" FORCE)
set(NV_USE_STATIC_WINCRT ON CACHE BOOL "")
FetchContent_Declare(sdk
    URL https://codeload.github.com/NVIDIA-Omniverse/PhysX/tar.gz/4f5f47733d72bc0966af6b1e469eb76acbae7d69
    URL_HASH SHA256=44f5d3349db4107335cf8acf3178fe6d398393e70e6ea3bd059765ab4e353510
    TLS_VERIFY ON
    SOURCE_SUBDIR physx)
FetchContent_MakeAvailable(sdk)

add_library(Toy3D.PhysX SHARED Bridge.cpp)
target_compile_features(Toy3D.PhysX PRIVATE cxx_std_17)
target_compile_definitions(Toy3D.PhysX PRIVATE PX_PHYSX_STATIC_LIB)
target_include_directories(Toy3D.PhysX PRIVATE "${sdk_SOURCE_DIR}/physx/include")
target_link_libraries(Toy3D.PhysX PRIVATE PhysXExtensions PhysXCooking PhysX PhysXCommon PhysXFoundation)
set_target_properties(Toy3D.PhysX PROPERTIES CXX_VISIBILITY_PRESET hidden)
configure_file("${sdk_SOURCE_DIR}/physx/LICENSE.md" PhysX-LICENSE.txt COPYONLY)
configure_file("${sdk_SOURCE_DIR}/LICENSE.md" NVIDIA-LICENSE.txt COPYONLY)
