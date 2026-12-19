namespace Sia.WebGPU.Example;

internal static class CornellBoxShaders
{
    private const string Uniforms = """
        struct Uniforms {
            camera_position_exposure: vec4f,
            camera_target_fov: vec4f,
            resolution_frame_sample_count: vec4f,
            render_settings_presentation: vec4f,
        }

        @group(0) @binding(1) var<uniform> uniforms: Uniforms;

        """;

    public const string Compute = Uniforms + """
        @group(0) @binding(0) var<storage, read_write> accumulation: array<vec4f>;

        struct Ray {
            origin: vec3f,
            direction: vec3f,
        }

        struct Hit {
            position: vec4f,
            normal: vec4f,
            albedo: vec4f,
            emission: vec4f,
        }

        const PI: f32 = 3.141592653589793;
        const EPSILON: f32 = 0.001;
        const DIFFUSE: u32 = 0u;
        const MIRROR: u32 = 1u;

        var<private> rng: u32;
        var<private> closest: Hit;

        fn random() -> f32 {
            var value = rng;
            value = (value ^ 61u) ^ (value >> 16u);
            value = value * 9u;
            value = value ^ (value >> 4u);
            value = value * 0x27d4eb2du;
            value = value ^ (value >> 15u);
            rng = value;
            return f32(value) * (1.0 / 4294967296.0);
        }

        fn rotate_y(value: vec3f, angle: f32) -> vec3f {
            let cosine = cos(angle);
            let sine = sin(angle);
            return vec3f(
                cosine * value.x + sine * value.z,
                value.y,
                -sine * value.x + cosine * value.z,
            );
        }

        fn commit_hit(
            ray: Ray,
            t: f32,
            normal: vec3f,
            albedo: vec3f,
            emission: vec3f,
            material: u32,
        ) {
            if (t > EPSILON && t < closest.position.w) {
                closest.position = vec4f(ray.origin + ray.direction * t, t);
                closest.normal = vec4f(normal, f32(material));
                closest.albedo = vec4f(albedo, 0.0);
                closest.emission = vec4f(emission, 0.0);
            }
        }

        fn intersect_room(ray: Ray) -> bool {
            let first = (vec3f(-1.0, 0.0, -1.0) - ray.origin) / ray.direction;
            let second = (vec3f(1.0, 2.0, 1.0) - ray.origin) / ray.direction;
            let nearest = min(first, second);
            let farthest = max(first, second);
            let near_t = max(max(nearest.x, nearest.y), nearest.z);
            let far_t = min(min(farthest.x, farthest.y), farthest.z);
            if (near_t > far_t || far_t <= EPSILON) {
                return false;
            }

            let t = select(far_t, near_t, near_t > EPSILON && near_t != second.z);
            if (t == second.z) {
                return true;
            }

            let point = ray.origin + ray.direction * t;
            var albedo = vec3f(0.76, 0.73, 0.68);
            var emission = vec3f(0.0);
            var normal = vec3f(0.0, 0.0, 1.0);
            if (t == first.x) {
                normal = vec3f(1.0, 0.0, 0.0);
                albedo = vec3f(0.63, 0.065, 0.05);
            } else if (t == second.x) {
                normal = vec3f(-1.0, 0.0, 0.0);
                albedo = vec3f(0.12, 0.45, 0.15);
            } else if (t == first.y) {
                normal = vec3f(0.0, 1.0, 0.0);
            } else if (t == second.y) {
                normal = vec3f(0.0, -1.0, 0.0);
                if (abs(point.x) < 0.36 && point.z > -0.42 && point.z < 0.24) {
                    albedo = vec3f(0.0);
                    emission = vec3f(18.0, 15.0, 10.5);
                }
            }

            commit_hit(ray, t, normal, albedo, emission, DIFFUSE);
            return true;
        }

        fn intersect_box(
            ray: Ray,
            center: vec3f,
            half_extent: vec3f,
            angle: f32,
            albedo: vec3f,
        ) {
            let local_origin = rotate_y(ray.origin - center, -angle);
            let local_direction = rotate_y(ray.direction, -angle);
            let inverse_direction = vec3f(1.0) / local_direction;
            let first = (-half_extent - local_origin) * inverse_direction;
            let second = (half_extent - local_origin) * inverse_direction;
            let nearest = min(first, second);
            let farthest = max(first, second);
            let near_t = max(max(nearest.x, nearest.y), nearest.z);
            let far_t = min(min(farthest.x, farthest.y), farthest.z);

            if (near_t <= EPSILON || near_t >= far_t || near_t >= closest.position.w) {
                return;
            }

            var local_normal = vec3f(0.0);
            if (near_t == nearest.x) {
                local_normal.x = select(1.0, -1.0, local_direction.x > 0.0);
            } else if (near_t == nearest.y) {
                local_normal.y = select(1.0, -1.0, local_direction.y > 0.0);
            }
            else {
                local_normal.z = select(1.0, -1.0, local_direction.z > 0.0);
            }

            commit_hit(ray, near_t, rotate_y(local_normal, angle), albedo, vec3f(0.0), DIFFUSE);
        }

        fn intersect_sphere(
            ray: Ray,
            center: vec3f,
            radius: f32,
            albedo: vec3f,
            material: u32,
        ) {
            let offset = ray.origin - center;
            let half_b = dot(offset, ray.direction);
            let c = dot(offset, offset) - radius * radius;
            let discriminant = half_b * half_b - c;
            if (discriminant <= 0.0) {
                return;
            }

            let root = -half_b - sqrt(discriminant);
            if (root > EPSILON && root < closest.position.w) {
                let position = ray.origin + ray.direction * root;
                commit_hit(ray, root, normalize(position - center), albedo, vec3f(0.0), material);
            }
        }

        fn intersect_scene(ray: Ray) -> Hit {
            closest = Hit(
                vec4f(0.0, 0.0, 0.0, 1e30),
                vec4f(0.0),
                vec4f(0.0),
                vec4f(0.0),
            );

            if (intersect_room(ray)) {
                intersect_objects(ray);
            }
            return closest;
        }

        fn intersect_objects(ray: Ray) {
            intersect_box(
                ray,
                vec3f(-0.38, 0.34, 0.15),
                vec3f(0.38, 0.34, 0.38),
                -0.24,
                vec3f(0.74, 0.70, 0.63),
            );
            intersect_box(
                ray,
                vec3f(0.39, 0.69, -0.29),
                vec3f(0.31, 0.69, 0.31),
                0.30,
                vec3f(0.70, 0.72, 0.69),
            );
            intersect_sphere(
                ray,
                vec3f(-0.38, 0.88, 0.15),
                0.22,
                vec3f(0.92, 0.76, 0.45),
                MIRROR,
            );
        }

        fn cosine_hemisphere(normal: vec3f) -> vec3f {
            let first = random();
            let second = random();
            let radius = sqrt(first);
            let angle = 2.0 * PI * second;
            let local = vec3f(radius * cos(angle), sqrt(max(0.0, 1.0 - first)), radius * sin(angle));
            let helper = select(vec3f(0.0, 1.0, 0.0), vec3f(1.0, 0.0, 0.0), abs(normal.y) > 0.999);
            let tangent = normalize(cross(helper, normal));
            let bitangent = cross(normal, tangent);
            return normalize(tangent * local.x + normal * local.y + bitangent * local.z);
        }

        fn sample_direct_light(hit: Hit) -> vec3f {
            let light_position = vec3f(
                mix(-0.36, 0.36, random()),
                1.999,
                mix(-0.42, 0.24, random()),
            );
            let to_light = light_position - hit.position.xyz;
            let distance_squared = dot(to_light, to_light);
            let distance = sqrt(distance_squared);
            let light_direction = to_light / distance;
            let surface_cosine = max(0.0, dot(hit.normal.xyz, light_direction));
            let light_cosine = max(0.0, light_direction.y);
            if (surface_cosine <= 0.0 || light_cosine <= 0.0) {
                return vec3f(0.0);
            }

            let shadow_ray = Ray(hit.position.xyz + hit.normal.xyz * EPSILON * 2.0, light_direction);
            closest.position.w = distance - 0.01;
            intersect_objects(shadow_ray);
            if (closest.position.w < distance - 0.01) {
                return vec3f(0.0);
            }

            let light_area = 0.72 * 0.66;
            let light_emission = vec3f(18.0, 15.0, 10.5);
            return hit.albedo.xyz * light_emission * (surface_cosine * light_cosine * light_area / (PI * distance_squared));
        }

        fn make_camera_ray(pixel: vec2u) -> Ray {
            let resolution = uniforms.resolution_frame_sample_count.xy;
            let jitter = vec2f(random(), random());
            let screen = ((vec2f(pixel) + jitter) / resolution) * 2.0 - vec2f(1.0);
            let camera_position = uniforms.camera_position_exposure.xyz;
            let forward = normalize(uniforms.camera_target_fov.xyz - camera_position);
            let right = normalize(cross(forward, vec3f(0.0, 1.0, 0.0)));
            let up = cross(right, forward);
            let aspect = resolution.x / resolution.y;
            let scale = tan(uniforms.camera_target_fov.w * 0.5);
            var direction = normalize(
                forward
                    + right * screen.x * aspect * scale
                    - up * screen.y * scale,
            );

            let aperture = uniforms.render_settings_presentation.y;
            let focus_distance = uniforms.render_settings_presentation.z;
            let radius_seed = random();
            let angle_seed = random();
            if (aperture <= 0.0) {
                return Ray(camera_position, direction);
            }
            let disk_radius = sqrt(radius_seed) * aperture;
            let disk_angle = angle_seed * 2.0 * PI;
            let lens_offset = right * (cos(disk_angle) * disk_radius) + up * (sin(disk_angle) * disk_radius);
            let focus_point = camera_position + direction * focus_distance;
            let origin = camera_position + lens_offset;
            direction = normalize(focus_point - origin);
            return Ray(origin, direction);
        }

        fn trace_path(initial_ray: Ray) -> vec3f {
            var ray = initial_ray;
            var throughput = vec3f(1.0);
            var radiance = vec3f(0.0);
            var previous_was_specular = true;
            let bounce_limit = u32(uniforms.render_settings_presentation.x);

            for (var bounce = 0u; bounce < 12u; bounce++) {
                if (bounce >= bounce_limit) {
                    break;
                }

                let hit = intersect_scene(ray);
                if (hit.position.w >= 1e29) {
                    break;
                }

                if (dot(hit.emission.xyz, hit.emission.xyz) > 0.0) {
                    if (previous_was_specular) {
                        radiance += throughput * hit.emission.xyz;
                    }
                    break;
                }

                if (u32(hit.normal.w) == MIRROR) {
                    throughput *= hit.albedo.xyz;
                    ray = Ray(hit.position.xyz + hit.normal.xyz * EPSILON * 2.0, reflect(ray.direction, hit.normal.xyz));
                    previous_was_specular = true;
                    continue;
                }

                radiance += throughput * sample_direct_light(hit);
                if (bounce + 1u >= bounce_limit) {
                    break;
                }
                throughput *= hit.albedo.xyz;
                previous_was_specular = false;

                if (bounce >= 3u) {
                    let survival = clamp(max(max(throughput.r, throughput.g), throughput.b), 0.1, 0.95);
                    if (random() > survival) {
                        break;
                    }
                    throughput /= survival;
                }

                let direction = cosine_hemisphere(hit.normal.xyz);
                ray = Ray(hit.position.xyz + hit.normal.xyz * EPSILON * 2.0, direction);
            }

            return radiance;
        }

        @compute @workgroup_size(8, 8)
        fn PathCompute(@builtin(global_invocation_id) id: vec3u) {
            let pixel = id.xy;
            let size = vec2u(uniforms.resolution_frame_sample_count.xy);
            if (pixel.x >= size.x || pixel.y >= size.y) {
                return;
            }
            let index = pixel.y * size.x + pixel.x;
            let frame = u32(uniforms.resolution_frame_sample_count.z);
            let sample_count = u32(uniforms.resolution_frame_sample_count.w);
            var sample_sum = vec3f(0.0);

            for (var sample = 0u; sample < 8u; sample++) {
                if (sample >= sample_count) {
                    break;
                }
                rng = (pixel.x * 1973u + pixel.y * 9277u + frame * 26699u + sample * 17431u) | 1u;
                let ray = make_camera_ray(pixel);
                sample_sum += trace_path(ray);
            }

            let sample_average = sample_sum / f32(max(sample_count, 1u));
            var previous = vec3f(0.0);
            if (frame > 0u) {
                previous = accumulation[index].rgb;
            }
            let accumulated = previous + (sample_average - previous) / f32(frame + 1u);
            accumulation[index] = vec4f(accumulated, 1.0);
        }
        """;

    public const string Source = Uniforms + """
        @group(0) @binding(0) var<storage, read> accumulation: array<vec4f>;

        struct VertexOutput {
            @builtin(position) position: vec4f,
            @location(0) uv: vec4f,
        }

        @vertex
        fn FullscreenVertex(@builtin(vertex_index) vertex_index: u32) -> VertexOutput {
            var positions = array<vec2f, 3>(
                vec2f(-1.0, -1.0),
                vec2f(3.0, -1.0),
                vec2f(-1.0, 3.0),
            );

            var output: VertexOutput;
            let position = positions[vertex_index];
            output.position = vec4f(position, 0.0, 1.0);
            output.uv = vec4f(position * 0.5 + vec2f(0.5), 0.0, 1.0);
            return output;
        }

        fn aces_filmic(color: vec3f) -> vec3f {
            let numerator = color * (2.51 * color + vec3f(0.03));
            let denominator = color * (2.43 * color + vec3f(0.59)) + vec3f(0.14);
            return clamp(numerator / denominator, vec3f(0.0), vec3f(1.0));
        }

        @fragment
        fn PresentFragment(input: VertexOutput) -> @location(0) vec4f {
            let pixel = vec2u(input.position.xy);
            let width = u32(uniforms.resolution_frame_sample_count.x);
            var color = accumulation[pixel.y * width + pixel.x].rgb;
            color = aces_filmic(color * uniforms.camera_position_exposure.w);
            if (uniforms.render_settings_presentation.w < 0.5) {
                color = pow(color, vec3f(1.0 / 2.2));
            }

            let centered = input.uv.xy * 2.0 - vec2f(1.0);
            let vignette = 1.0 - 0.12 * dot(centered, centered);
            return vec4f(color * vignette, 1.0);
        }
        """;
}
