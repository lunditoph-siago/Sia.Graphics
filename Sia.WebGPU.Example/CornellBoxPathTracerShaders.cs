using Sia.Math;
using Sia.Shader;

namespace Sia.WebGPU.Example;

internal static class CornellBoxPathTracerShaders
{
    private const float k_Pi = 3.14159265358979f;
    private const float k_Epsilon = 0.001f;
    private const uint k_Diffuse = 0u;
    private const uint k_Mirror = 1u;

    [ComputeShader(8, 8)]
    public static void PathCompute(
        StorageBuffer<float4> accumulation,
        float cameraX,
        float cameraY,
        float cameraZ,
        float exposure,
        float targetX,
        float targetY,
        float targetZ,
        float fieldOfView,
        float resolutionX,
        float resolutionY,
        float frame,
        float sampleCount,
        float bounceLimit,
        float aperture,
        float focusDistance,
        float gammaToggle)
    {
        var pixelX = Gpu.GlobalInvocationId.X;
        var pixelY = Gpu.GlobalInvocationId.Y;
        if (pixelX >= (uint)resolutionX) return;
        if (pixelY >= (uint)resolutionY) return;

        var pixel = pixelY * (uint)resolutionX + pixelX;
        var frameIndex = (uint)frame;
        var sampleTotal = (uint)sampleCount;
        var bounceTotal = (uint)bounceLimit;
        var cameraPosition = new float3(cameraX, cameraY, cameraZ);
        var cameraTarget = new float3(targetX, targetY, targetZ);
        var resolution = new float3(resolutionX, resolutionY, 0.0f);

        var forward = math.normalize(cameraTarget - cameraPosition);
        var right = math.normalize(math.cross(forward, new float3(0.0f, 1.0f, 0.0f)));
        var up = math.cross(right, forward);
        var aspect = resolution.x / resolution.y;
        var scale = math.sin(fieldOfView * 0.5f) / math.cos(fieldOfView * 0.5f);

        var sampleSumX = 0.0f;
        var sampleSumY = 0.0f;
        var sampleSumZ = 0.0f;

        for (var sample = 0u; sample < 8u; sample++) {
            if (sample >= sampleTotal) {
                break;
            }

            var state = (pixelX * 1973u + pixelY * 9277u + frameIndex * 26699u + sample * 17431u) | 1u;

            // ---- make_camera_ray ----
            state = (state ^ 61u) ^ (state >> 16);
            state = state * 9u;
            state = state ^ (state >> 4);
            state = state * 0x27d4eb2du;
            state = state ^ (state >> 15);
            var jitterX = (float)state * (1.0f / 4294967296.0f);

            state = (state ^ 61u) ^ (state >> 16);
            state = state * 9u;
            state = state ^ (state >> 4);
            state = state * 0x27d4eb2du;
            state = state ^ (state >> 15);
            var jitterY = (float)state * (1.0f / 4294967296.0f);

            var screenX = (((float)pixelX + jitterX) / resolution.x) * 2.0f - 1.0f;
            var screenY = (((float)pixelY + jitterY) / resolution.y) * 2.0f - 1.0f;

            var rayDirection = math.normalize(
                forward + right * (screenX * aspect * scale) - up * (screenY * scale));

            state = (state ^ 61u) ^ (state >> 16);
            state = state * 9u;
            state = state ^ (state >> 4);
            state = state * 0x27d4eb2du;
            state = state ^ (state >> 15);
            var diskRadiusSeed = (float)state * (1.0f / 4294967296.0f);

            state = (state ^ 61u) ^ (state >> 16);
            state = state * 9u;
            state = state ^ (state >> 4);
            state = state * 0x27d4eb2du;
            state = state ^ (state >> 15);
            var rayOrigin = cameraPosition;
            if (aperture > 0.0f) {
                var diskRadius = math.sqrt(diskRadiusSeed) * aperture;
                var diskAngle = ((float)state * (1.0f / 4294967296.0f)) * 2.0f * k_Pi;
                var lensOffset = right * (math.cos(diskAngle) * diskRadius) + up * (math.sin(diskAngle) * diskRadius);
                var focusPoint = cameraPosition + rayDirection * focusDistance;
                rayOrigin = cameraPosition + lensOffset;
                rayDirection = math.normalize(focusPoint - rayOrigin);
            }

            // ---- trace_path ----
            var throughput = new float3(1.0f, 1.0f, 1.0f);
            var radianceX = 0.0f;
            var radianceY = 0.0f;
            var radianceZ = 0.0f;
            var previousWasSpecular = 1u;

            for (var bounce = 0u; bounce < 12u; bounce++) {
                if (bounce >= bounceTotal) {
                    break;
                }

                // ---- intersect_scene(ray) ----
                var hitT = 1e30f;
                var hitPosition = new float3(0.0f, 0.0f, 0.0f);
                var hitNormal = new float3(0.0f, 0.0f, 0.0f);
                var hitAlbedo = new float3(0.0f, 0.0f, 0.0f);
                var hitEmission = new float3(0.0f, 0.0f, 0.0f);
                var hitMaterial = k_Diffuse;

                {
                    var first = (new float3(-1.0f, 0.0f, -1.0f) - rayOrigin) / rayDirection;
                    var second = (new float3(1.0f, 2.0f, 1.0f) - rayOrigin) / rayDirection;
                    var nearest = math.min(first, second);
                    var farthest = math.max(first, second);
                    var nearT = math.max(math.max(nearest.x, nearest.y), nearest.z);
                    var farT = math.min(math.min(farthest.x, farthest.y), farthest.z);
                    if ((nearT > farT) | (farT <= k_Epsilon)) break;
                    var t = math.select(farT, nearT, (nearT > k_Epsilon) & (nearT != second.z));
                    if (t != second.z) {
                        hitT = t;
                        hitPosition = rayOrigin + rayDirection * t;
                        hitAlbedo = new float3(0.76f, 0.73f, 0.68f);
                        if (t == first.x) {
                            hitNormal = new float3(1.0f, 0.0f, 0.0f);
                            hitAlbedo = new float3(0.63f, 0.065f, 0.05f);
                        }
                        else if (t == second.x) {
                            hitNormal = new float3(-1.0f, 0.0f, 0.0f);
                            hitAlbedo = new float3(0.12f, 0.45f, 0.15f);
                        }
                        else if (t == first.y) {
                            hitNormal = new float3(0.0f, 1.0f, 0.0f);
                        }
                        else if (t == second.y) {
                            hitNormal = new float3(0.0f, -1.0f, 0.0f);
                            if ((math.abs(hitPosition.x) < 0.36f) & (hitPosition.z > -0.42f) & (hitPosition.z < 0.24f)) {
                                hitAlbedo = new float3(0.0f, 0.0f, 0.0f);
                                hitEmission = new float3(18.0f, 15.0f, 10.5f);
                            }
                        }
                        else {
                            hitNormal = new float3(0.0f, 0.0f, 1.0f);
                        }
                    }
                }

                // intersect_box #1: center (-0.38, 0.34, 0.15), half-extent (0.38, 0.34, 0.38), angle -0.24
                {
                    var angle = -0.24f;
                    var cosine = math.cos(angle);
                    var sine = -math.sin(angle);
                    var relativeOrigin = rayOrigin - new float3(-0.38f, 0.34f, 0.15f);
                    var localOrigin = new float3(
                        cosine * relativeOrigin.x + sine * relativeOrigin.z,
                        relativeOrigin.y,
                        -sine * relativeOrigin.x + cosine * relativeOrigin.z);
                    var localDirection = new float3(
                        cosine * rayDirection.x + sine * rayDirection.z,
                        rayDirection.y,
                        -sine * rayDirection.x + cosine * rayDirection.z);
                    var halfExtent = new float3(0.38f, 0.34f, 0.38f);
                    var inverseDirection = new float3(1.0f, 1.0f, 1.0f) / localDirection;
                    var first = (-halfExtent - localOrigin) * inverseDirection;
                    var second = (halfExtent - localOrigin) * inverseDirection;
                    var nearest = math.min(first, second);
                    var farthest = math.max(first, second);
                    var nearT = math.max(math.max(nearest.x, nearest.y), nearest.z);
                    var farT = math.min(math.min(farthest.x, farthest.y), farthest.z);

                    if ((nearT > k_Epsilon) & (nearT < farT) & (nearT < hitT)) {
                        var localNormalX = 0.0f;
                        var localNormalY = 0.0f;
                        var localNormalZ = 0.0f;
                        if (nearT == nearest.x) {
                            localNormalX = math.select(1.0f, -1.0f, localDirection.x > 0.0f);
                        }
                        else if (nearT == nearest.y) {
                            localNormalY = math.select(1.0f, -1.0f, localDirection.y > 0.0f);
                        }
                        else {
                            localNormalZ = math.select(1.0f, -1.0f, localDirection.z > 0.0f);
                        }
                        var localNormal = new float3(localNormalX, localNormalY, localNormalZ);
                        var normal = new float3(
                            cosine * localNormal.x - sine * localNormal.z,
                            localNormal.y,
                            sine * localNormal.x + cosine * localNormal.z);

                        hitT = nearT;
                        hitPosition = rayOrigin + rayDirection * nearT;
                        hitNormal = normal;
                        hitAlbedo = new float3(0.74f, 0.70f, 0.63f);
                        hitEmission = new float3(0.0f, 0.0f, 0.0f);
                        hitMaterial = k_Diffuse;
                    }
                }

                // intersect_box #2: center (0.39, 0.69, -0.29), half-extent (0.31, 0.69, 0.31), angle 0.30
                {
                    var angle = 0.30f;
                    var cosine = math.cos(angle);
                    var sine = -math.sin(angle);
                    var relativeOrigin = rayOrigin - new float3(0.39f, 0.69f, -0.29f);
                    var localOrigin = new float3(
                        cosine * relativeOrigin.x + sine * relativeOrigin.z,
                        relativeOrigin.y,
                        -sine * relativeOrigin.x + cosine * relativeOrigin.z);
                    var localDirection = new float3(
                        cosine * rayDirection.x + sine * rayDirection.z,
                        rayDirection.y,
                        -sine * rayDirection.x + cosine * rayDirection.z);
                    var halfExtent = new float3(0.31f, 0.69f, 0.31f);
                    var inverseDirection = new float3(1.0f, 1.0f, 1.0f) / localDirection;
                    var first = (-halfExtent - localOrigin) * inverseDirection;
                    var second = (halfExtent - localOrigin) * inverseDirection;
                    var nearest = math.min(first, second);
                    var farthest = math.max(first, second);
                    var nearT = math.max(math.max(nearest.x, nearest.y), nearest.z);
                    var farT = math.min(math.min(farthest.x, farthest.y), farthest.z);

                    if ((nearT > k_Epsilon) & (nearT < farT) & (nearT < hitT)) {
                        var localNormalX = 0.0f;
                        var localNormalY = 0.0f;
                        var localNormalZ = 0.0f;
                        if (nearT == nearest.x) {
                            localNormalX = math.select(1.0f, -1.0f, localDirection.x > 0.0f);
                        }
                        else if (nearT == nearest.y) {
                            localNormalY = math.select(1.0f, -1.0f, localDirection.y > 0.0f);
                        }
                        else {
                            localNormalZ = math.select(1.0f, -1.0f, localDirection.z > 0.0f);
                        }
                        var localNormal = new float3(localNormalX, localNormalY, localNormalZ);
                        var normal = new float3(
                            cosine * localNormal.x - sine * localNormal.z,
                            localNormal.y,
                            sine * localNormal.x + cosine * localNormal.z);

                        hitT = nearT;
                        hitPosition = rayOrigin + rayDirection * nearT;
                        hitNormal = normal;
                        hitAlbedo = new float3(0.70f, 0.72f, 0.69f);
                        hitEmission = new float3(0.0f, 0.0f, 0.0f);
                        hitMaterial = k_Diffuse;
                    }
                }

                // intersect_sphere: center (-0.38, 0.88, 0.15), radius 0.22, mirror
                {
                    var center = new float3(-0.38f, 0.88f, 0.15f);
                    var radius = 0.22f;
                    var offset = rayOrigin - center;
                    var halfB = math.dot(offset, rayDirection);
                    var c = math.dot(offset, offset) - radius * radius;
                    var discriminant = halfB * halfB - c;
                    if (discriminant > 0.0f) {
                        var root = -halfB - math.sqrt(discriminant);
                        if ((root > k_Epsilon) & (root < hitT)) {
                            var position = rayOrigin + rayDirection * root;
                            hitT = root;
                            hitPosition = position;
                            hitNormal = math.normalize(position - center);
                            hitAlbedo = new float3(0.92f, 0.76f, 0.45f);
                            hitEmission = new float3(0.0f, 0.0f, 0.0f);
                            hitMaterial = k_Mirror;
                        }
                    }
                }
                // ---- end intersect_scene ----

                // The structured-control-flow lowering can't handle deeply
                // nested/scattered break/continue; an exclusive if/else-if
                // chain works far better than independently guarded ifs.
                // shouldBreak still covers the single end-of-loop break;
                // the WGSL "mirror bounce" continue becomes its own branch.
                var shouldBreak = false;

                if (hitT >= 1e29f) {
                    shouldBreak = true;
                }
                else if (math.dot(hitEmission, hitEmission) > 0.0f) {
                    // previousWasSpecular is always 0u/1u: multiplying by it
                    // as a mask is exactly the original `if` guard, without
                    // a nested branch the structurizer chokes on here.
                    var specularMask = (float)previousWasSpecular;
                    radianceX += throughput.x * hitEmission.x * specularMask;
                    radianceY += throughput.y * hitEmission.y * specularMask;
                    radianceZ += throughput.z * hitEmission.z * specularMask;
                    shouldBreak = true;
                }
                else if (hitMaterial == k_Mirror) {
                    throughput = throughput * hitAlbedo;
                    rayOrigin = hitPosition + hitNormal * (k_Epsilon * 2.0f);
                    rayDirection = math.reflect(rayDirection, hitNormal);
                    previousWasSpecular = 1u;
                }
                else {
                    // ---- sample_direct_light(hit, state) ----
                    {
                        state = (state ^ 61u) ^ (state >> 16);
                        state = state * 9u;
                        state = state ^ (state >> 4);
                        state = state * 0x27d4eb2du;
                        state = state ^ (state >> 15);
                        var lightSeedX = (float)state * (1.0f / 4294967296.0f);
                        var lightPositionX = -0.36f + (0.36f - -0.36f) * lightSeedX;

                        state = (state ^ 61u) ^ (state >> 16);
                        state = state * 9u;
                        state = state ^ (state >> 4);
                        state = state * 0x27d4eb2du;
                        state = state ^ (state >> 15);
                        var lightSeedZ = (float)state * (1.0f / 4294967296.0f);
                        var lightPositionZ = -0.42f + (0.24f - -0.42f) * lightSeedZ;

                        var lightPosition = new float3(lightPositionX, 1.999f, lightPositionZ);
                        var toLight = lightPosition - hitPosition;
                        var distanceSquared = math.dot(toLight, toLight);
                        var distance = math.sqrt(distanceSquared);
                        var lightDirection = toLight / distance;
                        var surfaceCosine = math.max(0.0f, math.dot(hitNormal, lightDirection));
                        var lightCosine = math.max(0.0f, lightDirection.y);

                        if ((surfaceCosine > 0.0f) & (lightCosine > 0.0f)) {
                            var shadowOrigin = hitPosition + hitNormal * (k_Epsilon * 2.0f);
                            var shadowDirection = lightDirection;

                            // ---- intersect_scene(shadow_ray) ----
                            var blockerT = 1e30f;
                            {
                                // Shadow-ray box test #1 (same box as the primary-ray test above).
                                {
                                    var angle = -0.24f;
                                    var center = new float3(-0.38f, 0.34f, 0.15f);
                                    var halfExtent = new float3(0.38f, 0.34f, 0.38f);
                                    var cosine = math.cos(angle);
                                    var sine = -math.sin(angle);
                                    var relativeOrigin = shadowOrigin - center;
                                    var localOrigin = new float3(
                                        cosine * relativeOrigin.x + sine * relativeOrigin.z,
                                        relativeOrigin.y,
                                        -sine * relativeOrigin.x + cosine * relativeOrigin.z);
                                    var localDirection = new float3(
                                        cosine * shadowDirection.x + sine * shadowDirection.z,
                                        shadowDirection.y,
                                        -sine * shadowDirection.x + cosine * shadowDirection.z);
                                    var inverseDirection = new float3(1.0f, 1.0f, 1.0f) / localDirection;
                                    var first = (-halfExtent - localOrigin) * inverseDirection;
                                    var second = (halfExtent - localOrigin) * inverseDirection;
                                    var nearest = math.min(first, second);
                                    var farthest = math.max(first, second);
                                    var nearT = math.max(math.max(nearest.x, nearest.y), nearest.z);
                                    var farT = math.min(math.min(farthest.x, farthest.y), farthest.z);
                                    if ((nearT > k_Epsilon) & (nearT < farT) & (nearT < blockerT)) {
                                        blockerT = nearT;
                                    }
                                }

                                // Shadow-ray box test #2.
                                {
                                    var angle = 0.30f;
                                    var center = new float3(0.39f, 0.69f, -0.29f);
                                    var halfExtent = new float3(0.31f, 0.69f, 0.31f);
                                    var cosine = math.cos(angle);
                                    var sine = -math.sin(angle);
                                    var relativeOrigin = shadowOrigin - center;
                                    var localOrigin = new float3(
                                        cosine * relativeOrigin.x + sine * relativeOrigin.z,
                                        relativeOrigin.y,
                                        -sine * relativeOrigin.x + cosine * relativeOrigin.z);
                                    var localDirection = new float3(
                                        cosine * shadowDirection.x + sine * shadowDirection.z,
                                        shadowDirection.y,
                                        -sine * shadowDirection.x + cosine * shadowDirection.z);
                                    var inverseDirection = new float3(1.0f, 1.0f, 1.0f) / localDirection;
                                    var first = (-halfExtent - localOrigin) * inverseDirection;
                                    var second = (halfExtent - localOrigin) * inverseDirection;
                                    var nearest = math.min(first, second);
                                    var farthest = math.max(first, second);
                                    var nearT = math.max(math.max(nearest.x, nearest.y), nearest.z);
                                    var farT = math.min(math.min(farthest.x, farthest.y), farthest.z);
                                    if ((nearT > k_Epsilon) & (nearT < farT) & (nearT < blockerT)) {
                                        blockerT = nearT;
                                    }
                                }

                                var sphereCenter = new float3(-0.38f, 0.88f, 0.15f);
                                var sphereRadius = 0.22f;
                                var sphereOffset = shadowOrigin - sphereCenter;
                                var halfB = math.dot(sphereOffset, shadowDirection);
                                var sphereC = math.dot(sphereOffset, sphereOffset) - sphereRadius * sphereRadius;
                                var discriminant = halfB * halfB - sphereC;
                                if (discriminant > 0.0f) {
                                    var root = -halfB - math.sqrt(discriminant);
                                    if ((root > k_Epsilon) & (root < blockerT)) {
                                        blockerT = root;
                                    }
                                }
                            }
                            // ---- end intersect_scene(shadow_ray) ----

                            if (blockerT >= distance - 0.01f) {
                                var lightArea = 0.72f * 0.66f;
                                var lightEmissionX = 18.0f;
                                var lightEmissionY = 15.0f;
                                var lightEmissionZ = 10.5f;
                                var factor = surfaceCosine * lightCosine * lightArea / (k_Pi * distanceSquared);
                                radianceX += throughput.x * hitAlbedo.x * lightEmissionX * factor;
                                radianceY += throughput.y * hitAlbedo.y * lightEmissionY * factor;
                                radianceZ += throughput.z * hitAlbedo.z * lightEmissionZ * factor;
                            }
                        }
                    }
                    // ---- end sample_direct_light ----

                    throughput = throughput * hitAlbedo;
                    previousWasSpecular = 0u;

                    shouldBreak = bounce + 1u >= bounceTotal;
                    if (!shouldBreak & (bounce >= 3u)) {
                        var survival = math.max(0.1f, math.min(0.95f, math.max(math.max(throughput.x, throughput.y), throughput.z)));
                        state = (state ^ 61u) ^ (state >> 16);
                        state = state * 9u;
                        state = state ^ (state >> 4);
                        state = state * 0x27d4eb2du;
                        state = state ^ (state >> 15);
                        var survivalSeed = (float)state * (1.0f / 4294967296.0f);
                        if (survivalSeed > survival) {
                            shouldBreak = true;
                        }
                        else {
                            throughput = throughput / survival;
                        }
                    }

                    if (!shouldBreak) {
                        // ---- cosine_hemisphere(hit.normal, state) ----
                        state = (state ^ 61u) ^ (state >> 16);
                        state = state * 9u;
                        state = state ^ (state >> 4);
                        state = state * 0x27d4eb2du;
                        state = state ^ (state >> 15);
                        var hemisphereSeed0 = (float)state * (1.0f / 4294967296.0f);

                        state = (state ^ 61u) ^ (state >> 16);
                        state = state * 9u;
                        state = state ^ (state >> 4);
                        state = state * 0x27d4eb2du;
                        state = state ^ (state >> 15);
                        var hemisphereSeed1 = (float)state * (1.0f / 4294967296.0f);

                        var hemisphereRadius = math.sqrt(hemisphereSeed0);
                        var hemisphereAngle = 2.0f * k_Pi * hemisphereSeed1;
                        var localX = hemisphereRadius * math.cos(hemisphereAngle);
                        var localY = math.sqrt(math.max(0.0f, 1.0f - hemisphereSeed0));
                        var localZ = hemisphereRadius * math.sin(hemisphereAngle);
                        var helper = new float3(0.0f, 1.0f, 0.0f);
                        if (math.abs(hitNormal.y) > 0.999f) {
                            helper = new float3(1.0f, 0.0f, 0.0f);
                        }
                        var tangent = math.normalize(math.cross(helper, hitNormal));
                        var bitangent = math.cross(hitNormal, tangent);
                        var bounceDirection = math.normalize(tangent * localX + hitNormal * localY + bitangent * localZ);

                        rayOrigin = hitPosition + hitNormal * (k_Epsilon * 2.0f);
                        rayDirection = bounceDirection;
                    }
                } // end diffuse-surface else branch

                if (shouldBreak) {
                    break;
                }
            }

            sampleSumX += radianceX;
            sampleSumY += radianceY;
            sampleSumZ += radianceZ;
        }

        var sampleDivisor = math.max(1.0f, sampleCount);
        var averageX = sampleSumX / sampleDivisor;
        var averageY = sampleSumY / sampleDivisor;
        var averageZ = sampleSumZ / sampleDivisor;

        var accumulatedX = averageX;
        var accumulatedY = averageY;
        var accumulatedZ = averageZ;
        if (frame > 0.0f) {
            var previous = accumulation[pixel];
            var sampleWeight = 1.0f / (frame + 1.0f);
            accumulatedX = previous.x + (averageX - previous.x) * sampleWeight;
            accumulatedY = previous.y + (averageY - previous.y) * sampleWeight;
            accumulatedZ = previous.z + (averageZ - previous.z) * sampleWeight;
        }

        accumulation[pixel] = new float4(accumulatedX, accumulatedY, accumulatedZ, 1.0f);
    }

    [FragmentShader]
    public static void PresentFragment(
        ReadOnlyStorageBuffer<float4> accumulation,
        float cameraX,
        float cameraY,
        float cameraZ,
        float exposure,
        float targetX,
        float targetY,
        float targetZ,
        float fieldOfView,
        float resolutionX,
        float resolutionY,
        float frame,
        float sampleCount,
        float bounceLimit,
        float aperture,
        float focusDistance,
        float gammaToggle)
    {
        var pixelX = (uint)Gpu.GetFragmentPosition(0);
        var pixelY = (uint)Gpu.GetFragmentPosition(1);
        var color = accumulation[pixelY * (uint)resolutionX + pixelX];
        var red = color.x * exposure;
        var green = color.y * exposure;
        var blue = color.z * exposure;

        // aces_filmic
        var numeratorR = red * (2.51f * red + 0.03f);
        var numeratorG = green * (2.51f * green + 0.03f);
        var numeratorB = blue * (2.51f * blue + 0.03f);
        var denominatorR = red * (2.43f * red + 0.59f) + 0.14f;
        var denominatorG = green * (2.43f * green + 0.59f) + 0.14f;
        var denominatorB = blue * (2.43f * blue + 0.59f) + 0.14f;
        red = math.saturate(numeratorR / denominatorR);
        green = math.saturate(numeratorG / denominatorG);
        blue = math.saturate(numeratorB / denominatorB);

        if (gammaToggle < 0.5f) {
            var inverseGamma = 1.0f / 2.2f;
            red = math.pow(red, inverseGamma);
            green = math.pow(green, inverseGamma);
            blue = math.pow(blue, inverseGamma);
        }

        var u = Gpu.GetInput(0, 0) * 2.0f - 1.0f;
        var v = Gpu.GetInput(0, 1) * 2.0f - 1.0f;
        var vignette = 1.0f - 0.12f * (u * u + v * v);

        Gpu.SetOutput(0, red * vignette, green * vignette, blue * vignette, 1.0f);
    }
}
