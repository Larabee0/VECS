
#define EPSILON 1.0 / 512.0;

const uint8_t Cull_Mode_Flags_None = uint8_t(0);
const uint8_t Cull_Mode_Flags_Frustum = uint8_t(1);
const uint8_t Cull_Mode_Flags_Distance = uint8_t(2);
const uint8_t Cull_Mode_Flags_Depth = uint8_t(4);
const uint8_t Cull_Mode_Flags_All = Cull_Mode_Flags_Frustum | Cull_Mode_Flags_Distance | Cull_Mode_Flags_Depth;

// determines the cull modes of this object based on its flags and the cullData include/exclude masks and cull mode
bvec4 cullingMode(uint8_t objectCullFlags, uint8_t cullDataIncludeMask, uint8_t cullDataExcludeMask, uint8_t cullMode){
    
    bool includeMask = (objectCullFlags | cullDataIncludeMask) == cullDataIncludeMask;
    bool excludeMask = (objectCullFlags & ~cullDataExcludeMask) == objectCullFlags;

    return bvec4(
    	includeMask && excludeMask, // x = theoretically visible in this pass

    	(Cull_Mode_Flags_Frustum  | cullMode) == cullMode, // y = fustrum culling enable
    	(Cull_Mode_Flags_Distance | cullMode) == cullMode, // z = distance culling enable
    	(Cull_Mode_Flags_Depth    | cullMode) == cullMode); // w = depth pryamid culling enable
}

float square(float x){
	return x * x;
}


// does AABB intersects sphere?
// sphere vector contains position (xyz) and raduis (w)
bool AABB_Intersects_Sphere(vec4 bmin, vec4 bmax, vec4 sphere){
	float dmin = 0;
	for (int i = 0; i < 3; i++)
	{
		if     (sphere[i] < bmin[i]) dmin += square(sphere[i] - bmin[i]);
		else if(sphere[i] > bmax[i]) dmin += square(sphere[i] - bmax[i]);
	}

	return dmin <= square(sphere.w);
}

// does AABB intersect sphere? takes ObjectBounds (AABB) struct (see common_structures.glsl)
bool AABB_Intersects_Sphere(ObjectBounds bounds, vec4 sphere){
	
	float cullOveride = bounds.bMin.w;
	if(cullOveride > 0.5 && cullOveride < 2) return true;

	return AABB_Intersects_Sphere(bounds.bMin, bounds.bMax, sphere);
}
// AABB plane side check. returns true if the AABB is considered "behind" the plane
bool IsBehindPlane(vec4 bmin, vec4 bmax, vec4 plane){
	return dot(plane, bmin) < 0.0 &&
	       dot(plane, vec4(bmax.x, bmin.y, bmin.z, 1.0)) < 0.0 &&
	       dot(plane, vec4(bmin.x, bmax.y, bmin.z, 1.0)) < 0.0 &&
	       dot(plane, vec4(bmax.x, bmax.y, bmin.z, 1.0)) < 0.0 &&
	       dot(plane, vec4(bmin.x, bmin.y, bmax.z, 1.0)) < 0.0 &&
	       dot(plane, vec4(bmax.x, bmin.y, bmax.z, 1.0)) < 0.0 &&
	       dot(plane, vec4(bmin.x, bmax.y, bmax.z, 1.0)) < 0.0 &&
	       dot(plane, bmax) < 0.0;
}

// AABB Frustum cull overlap check against camera view projection matrix
bool IsVisible(ObjectBounds bounds, bool distanceCulling, mat4 viewProj)
{
	// need viewProj in row major for easy plane access
	viewProj = transpose(viewProj);
	vec4 bmin = bounds.bMin;
	float cullOveride = bmin.w;
	if(cullOveride > 0.5 && cullOveride < 2) return true;

	vec4 bmax = bounds.bMax;
	bmin.w = bmax.w = 1;
	
	vec4 plane = viewProj[3] - viewProj[0]; // right
	if(IsBehindPlane(bmin,bmax,plane)){
		return false;
	}

	plane = viewProj[3] + viewProj[0]; // left
	if(IsBehindPlane(bmin,bmax,plane)){
		return false;
	}

	plane = viewProj[3] + viewProj[1]; // top
	if(IsBehindPlane(bmin,bmax,plane)){
		return false;
	}

	plane = viewProj[3] - viewProj[1]; // bottom
	if(IsBehindPlane(bmin,bmax,plane)){
		return false;
	}

	if(!distanceCulling) return true;

	plane = viewProj[3] - viewProj[2]; // near
	if(IsBehindPlane(bmin,bmax,plane)){
		return false;
	}

	plane = viewProj[3] + viewProj[2]; // far
	if(IsBehindPlane(bmin,bmax,plane)){
		return false;
	}

	return true;
}

// https://gist.github.com/cmf028/81e8d3907035640ee0e3fdd69ada543f
// Optimised AABB transform function
ObjectBounds TransformAABB(ObjectBounds aabb, mat4 m) {
	
	vec3 center = (aabb.bMax.xyz + aabb.bMin.xyz) * 0.5;
	vec3 extents = aabb.bMax.xyz - center;

	vec3 t_center = (m * vec4(center,1.0)).xyz;

	mat3 abs_Mat = mat3(abs(m[0].xyz), abs(m[1].xyz), abs(m[2].xyz));
	vec3 t_extent = abs_Mat * extents;

	aabb.bMin.xyz = t_center - t_extent;
	aabb.bMax.xyz = t_center + t_extent;

	return aabb;
}

float triangleArea(vec2 a, vec2 b, vec2 c) {
	return ((a.x - c.x) * (b.y - a.y) - (a.x - b.x) * (c.y - a.y)) * 0.5;
}

vec4 getSphere(mat4[6] matrices, uint index) {
	return matrices[index / 4][index % 4];
}

vec3 getAABBCentre(vec4 bmin, vec4 bmax){
	vec3 extents = (bmax.xyz-bmin.xyz)*0.5;
	return bmin.xyz + extents;
}
vec3 getAABBSize(vec4 bmin, vec4 bmax){
	return (bmax.xyz - bmin.xyz);
}
float getAABBRadius(vec4 bmin, vec4 bmax){
	vec3 size = getAABBSize(bmin,bmax);
	return max(size.x,max(size.y,size.z))*0.5;
}