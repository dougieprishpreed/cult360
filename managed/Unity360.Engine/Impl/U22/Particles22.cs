using System;
using System.Collections.Generic;
using UnityEngine;

namespace Unity360.Engine
{
    /// <summary>
    /// Unity 2022.3's particle system natives scripts use: the modules' properties (a system whose script changes one gets
    /// its own copy of its settings, NParticleSystem.OwnConfig), Emit with the script's own values (every hit, dust and
    /// debris effect of Cult of the Lamb's BiomeConstants), Simulate, and the particles read and written back.
    /// </summary>
    public static unsafe partial class Icalls
    {
        static readonly PConfig noConfig = new PConfig();
        static PConfig Pc(ParticleSystem s) => Objects.Of(s) is NParticleSystem p ? p.Config : noConfig;
        static PConfig Pw(ParticleSystem s) => Objects.Of(s) is NParticleSystem p ? p.OwnConfig : new PConfig();
        static ParticleSystem.MinMaxCurve ToCurve(PCurve c, float def) => c != null ? c.To() : new ParticleSystem.MinMaxCurve(def);

        /// <summary>A managed curve's keys and wrap modes, copied.</summary>
        internal static List<Keyframe> CurveKeys(AnimationCurve a, out WrapMode pre, out WrapMode post)
        {
            pre = post = WrapMode.ClampForever;
            if (a == null) return new List<Keyframe>();
            var c = C(a.m_Ptr);
            pre = c.Pre; post = c.Post;
            return new List<Keyframe>(c.Keys);
        }
        public static Keyframe[] UnityEngine_AnimationCurve__GetKeys(AnimationCurve self) => C(self.m_Ptr).Keys.ToArray();

        // ------------------------------------------------------------ main

        public static float UnityEngine_ParticleSystem_MainModule__get_duration_Injected(ref ParticleSystem.MainModule self) => Pc(self.m_ParticleSystem).Duration;
        public static void UnityEngine_ParticleSystem_MainModule__set_duration_Injected(ref ParticleSystem.MainModule self, float value) { var c = Pw(self.m_ParticleSystem); c.Duration = Math.Max(0.05f, value); }
        public static bool UnityEngine_ParticleSystem_MainModule__get_loop_Injected(ref ParticleSystem.MainModule self) => Pc(self.m_ParticleSystem).Looping;
        public static void UnityEngine_ParticleSystem_MainModule__set_loop_Injected(ref ParticleSystem.MainModule self, bool value) { var c = Pw(self.m_ParticleSystem); c.Looping = value; }
        public static bool UnityEngine_ParticleSystem_MainModule__get_playOnAwake_Injected(ref ParticleSystem.MainModule self) => Pc(self.m_ParticleSystem).PlayOnAwake;
        public static void UnityEngine_ParticleSystem_MainModule__set_playOnAwake_Injected(ref ParticleSystem.MainModule self, bool value) { var c = Pw(self.m_ParticleSystem); c.PlayOnAwake = value; }
        public static bool UnityEngine_ParticleSystem_MainModule__get_useUnscaledTime_Injected(ref ParticleSystem.MainModule self) => Pc(self.m_ParticleSystem).Unscaled;
        public static void UnityEngine_ParticleSystem_MainModule__set_useUnscaledTime_Injected(ref ParticleSystem.MainModule self, bool value) { var c = Pw(self.m_ParticleSystem); c.Unscaled = value; }
        public static float UnityEngine_ParticleSystem_MainModule__get_simulationSpeed_Injected(ref ParticleSystem.MainModule self) => Pc(self.m_ParticleSystem).SimSpeed;
        public static void UnityEngine_ParticleSystem_MainModule__set_simulationSpeed_Injected(ref ParticleSystem.MainModule self, float value) { var c = Pw(self.m_ParticleSystem); c.SimSpeed = value; }
        public static int UnityEngine_ParticleSystem_MainModule__get_maxParticles_Injected(ref ParticleSystem.MainModule self) => Pc(self.m_ParticleSystem).MaxParticles;
        public static void UnityEngine_ParticleSystem_MainModule__set_maxParticles_Injected(ref ParticleSystem.MainModule self, int value) { var c = Pw(self.m_ParticleSystem); c.MaxParticles = Math.Clamp(value, 0, 4096); }
        public static ParticleSystemSimulationSpace UnityEngine_ParticleSystem_MainModule__get_simulationSpace_Injected(ref ParticleSystem.MainModule self) => (ParticleSystemSimulationSpace)Pc(self.m_ParticleSystem).Space;
        public static void UnityEngine_ParticleSystem_MainModule__set_simulationSpace_Injected(ref ParticleSystem.MainModule self, ParticleSystemSimulationSpace value) { var c = Pw(self.m_ParticleSystem); c.Space = (int)value; }
        public static ParticleSystemScalingMode UnityEngine_ParticleSystem_MainModule__get_scalingMode_Injected(ref ParticleSystem.MainModule self) => (ParticleSystemScalingMode)Pc(self.m_ParticleSystem).Scaling;
        public static void UnityEngine_ParticleSystem_MainModule__set_scalingMode_Injected(ref ParticleSystem.MainModule self, ParticleSystemScalingMode value) { var c = Pw(self.m_ParticleSystem); c.Scaling = (int)value; }
        public static ParticleSystemCullingMode UnityEngine_ParticleSystem_MainModule__get_cullingMode_Injected(ref ParticleSystem.MainModule self) => (ParticleSystemCullingMode)Pc(self.m_ParticleSystem).Culling;
        public static void UnityEngine_ParticleSystem_MainModule__set_cullingMode_Injected(ref ParticleSystem.MainModule self, ParticleSystemCullingMode value) { var c = Pw(self.m_ParticleSystem); c.Culling = (int)value; }
        public static bool UnityEngine_ParticleSystem_MainModule__get_startSize3D_Injected(ref ParticleSystem.MainModule self) => Pc(self.m_ParticleSystem).Size3D;
        public static void UnityEngine_ParticleSystem_MainModule__set_startSize3D_Injected(ref ParticleSystem.MainModule self, bool value) { var c = Pw(self.m_ParticleSystem); c.Size3D = value; c.Bound(); }
        public static bool UnityEngine_ParticleSystem_MainModule__get_startRotation3D_Injected(ref ParticleSystem.MainModule self) => Pc(self.m_ParticleSystem).Rotation3D;
        public static void UnityEngine_ParticleSystem_MainModule__set_startRotation3D_Injected(ref ParticleSystem.MainModule self, bool value) { var c = Pw(self.m_ParticleSystem); c.Rotation3D = value; }
        public static void UnityEngine_ParticleSystem_MainModule__get_startDelay_Injected(ref ParticleSystem.MainModule self, out ParticleSystem.MinMaxCurve ret) => ret = ToCurve(Pc(self.m_ParticleSystem).StartDelay, 0f);
        public static void UnityEngine_ParticleSystem_MainModule__set_startDelay_Injected(ref ParticleSystem.MainModule self, ref ParticleSystem.MinMaxCurve value) { var c = Pw(self.m_ParticleSystem); c.StartDelay = PCurve.From(value); }
        public static float UnityEngine_ParticleSystem_MainModule__get_startDelayMultiplier_Injected(ref ParticleSystem.MainModule self) => Pc(self.m_ParticleSystem).StartDelay?.Scalar ?? 0f;
        public static void UnityEngine_ParticleSystem_MainModule__set_startDelayMultiplier_Injected(ref ParticleSystem.MainModule self, float value) { var c = Pw(self.m_ParticleSystem); c.StartDelay = c.StartDelay?.Times(value) ?? PCurve.From(new ParticleSystem.MinMaxCurve(value)); }
        public static void UnityEngine_ParticleSystem_MainModule__get_startLifetime_Injected(ref ParticleSystem.MainModule self, out ParticleSystem.MinMaxCurve ret) => ret = ToCurve(Pc(self.m_ParticleSystem).Lifetime, 5f);
        public static void UnityEngine_ParticleSystem_MainModule__set_startLifetime_Injected(ref ParticleSystem.MainModule self, ref ParticleSystem.MinMaxCurve value) { var c = Pw(self.m_ParticleSystem); c.Lifetime = PCurve.From(value); }
        public static float UnityEngine_ParticleSystem_MainModule__get_startLifetimeMultiplier_Injected(ref ParticleSystem.MainModule self) => Pc(self.m_ParticleSystem).Lifetime?.Scalar ?? 5f;
        public static void UnityEngine_ParticleSystem_MainModule__set_startLifetimeMultiplier_Injected(ref ParticleSystem.MainModule self, float value) { var c = Pw(self.m_ParticleSystem); c.Lifetime = c.Lifetime?.Times(value) ?? PCurve.From(new ParticleSystem.MinMaxCurve(value)); }
        public static void UnityEngine_ParticleSystem_MainModule__get_startSpeed_Injected(ref ParticleSystem.MainModule self, out ParticleSystem.MinMaxCurve ret) => ret = ToCurve(Pc(self.m_ParticleSystem).Speed, 5f);
        public static void UnityEngine_ParticleSystem_MainModule__set_startSpeed_Injected(ref ParticleSystem.MainModule self, ref ParticleSystem.MinMaxCurve value) { var c = Pw(self.m_ParticleSystem); c.Speed = PCurve.From(value); }
        public static float UnityEngine_ParticleSystem_MainModule__get_startSpeedMultiplier_Injected(ref ParticleSystem.MainModule self) => Pc(self.m_ParticleSystem).Speed?.Scalar ?? 5f;
        public static void UnityEngine_ParticleSystem_MainModule__set_startSpeedMultiplier_Injected(ref ParticleSystem.MainModule self, float value) { var c = Pw(self.m_ParticleSystem); c.Speed = c.Speed?.Times(value) ?? PCurve.From(new ParticleSystem.MinMaxCurve(value)); }
        public static void UnityEngine_ParticleSystem_MainModule__get_startSize_Injected(ref ParticleSystem.MainModule self, out ParticleSystem.MinMaxCurve ret) => ret = ToCurve(Pc(self.m_ParticleSystem).Size, 1f);
        public static void UnityEngine_ParticleSystem_MainModule__set_startSize_Injected(ref ParticleSystem.MainModule self, ref ParticleSystem.MinMaxCurve value) { var c = Pw(self.m_ParticleSystem); c.Size = PCurve.From(value); c.Bound(); }
        public static float UnityEngine_ParticleSystem_MainModule__get_startSizeMultiplier_Injected(ref ParticleSystem.MainModule self) => Pc(self.m_ParticleSystem).Size?.Scalar ?? 1f;
        public static void UnityEngine_ParticleSystem_MainModule__set_startSizeMultiplier_Injected(ref ParticleSystem.MainModule self, float value) { var c = Pw(self.m_ParticleSystem); c.Size = c.Size?.Times(value) ?? PCurve.From(new ParticleSystem.MinMaxCurve(value)); c.Bound(); }
        public static void UnityEngine_ParticleSystem_MainModule__get_startSizeX_Injected(ref ParticleSystem.MainModule self, out ParticleSystem.MinMaxCurve ret) => ret = ToCurve(Pc(self.m_ParticleSystem).Size, 1f);
        public static void UnityEngine_ParticleSystem_MainModule__set_startSizeX_Injected(ref ParticleSystem.MainModule self, ref ParticleSystem.MinMaxCurve value) { var c = Pw(self.m_ParticleSystem); c.Size = PCurve.From(value); c.Bound(); }
        public static float UnityEngine_ParticleSystem_MainModule__get_startSizeXMultiplier_Injected(ref ParticleSystem.MainModule self) => Pc(self.m_ParticleSystem).Size?.Scalar ?? 1f;
        public static void UnityEngine_ParticleSystem_MainModule__set_startSizeXMultiplier_Injected(ref ParticleSystem.MainModule self, float value) { var c = Pw(self.m_ParticleSystem); c.Size = c.Size?.Times(value) ?? PCurve.From(new ParticleSystem.MinMaxCurve(value)); c.Bound(); }
        public static void UnityEngine_ParticleSystem_MainModule__get_startSizeY_Injected(ref ParticleSystem.MainModule self, out ParticleSystem.MinMaxCurve ret) => ret = ToCurve(Pc(self.m_ParticleSystem).SizeY, 1f);
        public static void UnityEngine_ParticleSystem_MainModule__set_startSizeY_Injected(ref ParticleSystem.MainModule self, ref ParticleSystem.MinMaxCurve value) { var c = Pw(self.m_ParticleSystem); c.SizeY = PCurve.From(value); c.Bound(); }
        public static float UnityEngine_ParticleSystem_MainModule__get_startSizeYMultiplier_Injected(ref ParticleSystem.MainModule self) => Pc(self.m_ParticleSystem).SizeY?.Scalar ?? 1f;
        public static void UnityEngine_ParticleSystem_MainModule__set_startSizeYMultiplier_Injected(ref ParticleSystem.MainModule self, float value) { var c = Pw(self.m_ParticleSystem); c.SizeY = c.SizeY?.Times(value) ?? PCurve.From(new ParticleSystem.MinMaxCurve(value)); c.Bound(); }
        public static void UnityEngine_ParticleSystem_MainModule__get_startSizeZ_Injected(ref ParticleSystem.MainModule self, out ParticleSystem.MinMaxCurve ret) => ret = ToCurve(Pc(self.m_ParticleSystem).SizeZ, 1f);
        public static void UnityEngine_ParticleSystem_MainModule__set_startSizeZ_Injected(ref ParticleSystem.MainModule self, ref ParticleSystem.MinMaxCurve value) { var c = Pw(self.m_ParticleSystem); c.SizeZ = PCurve.From(value); c.Bound(); }
        public static float UnityEngine_ParticleSystem_MainModule__get_startSizeZMultiplier_Injected(ref ParticleSystem.MainModule self) => Pc(self.m_ParticleSystem).SizeZ?.Scalar ?? 1f;
        public static void UnityEngine_ParticleSystem_MainModule__set_startSizeZMultiplier_Injected(ref ParticleSystem.MainModule self, float value) { var c = Pw(self.m_ParticleSystem); c.SizeZ = c.SizeZ?.Times(value) ?? PCurve.From(new ParticleSystem.MinMaxCurve(value)); c.Bound(); }
        public static void UnityEngine_ParticleSystem_MainModule__get_startRotation_Injected(ref ParticleSystem.MainModule self, out ParticleSystem.MinMaxCurve ret) => ret = ToCurve(Pc(self.m_ParticleSystem).Rot, 0f);
        public static void UnityEngine_ParticleSystem_MainModule__set_startRotation_Injected(ref ParticleSystem.MainModule self, ref ParticleSystem.MinMaxCurve value) { var c = Pw(self.m_ParticleSystem); c.Rot = PCurve.From(value); }
        public static float UnityEngine_ParticleSystem_MainModule__get_startRotationMultiplier_Injected(ref ParticleSystem.MainModule self) => Pc(self.m_ParticleSystem).Rot?.Scalar ?? 0f;
        public static void UnityEngine_ParticleSystem_MainModule__set_startRotationMultiplier_Injected(ref ParticleSystem.MainModule self, float value) { var c = Pw(self.m_ParticleSystem); c.Rot = c.Rot?.Times(value) ?? PCurve.From(new ParticleSystem.MinMaxCurve(value)); }
        public static void UnityEngine_ParticleSystem_MainModule__get_startRotationX_Injected(ref ParticleSystem.MainModule self, out ParticleSystem.MinMaxCurve ret) => ret = ToCurve(Pc(self.m_ParticleSystem).RotX, 0f);
        public static void UnityEngine_ParticleSystem_MainModule__set_startRotationX_Injected(ref ParticleSystem.MainModule self, ref ParticleSystem.MinMaxCurve value) { var c = Pw(self.m_ParticleSystem); c.RotX = PCurve.From(value); }
        public static float UnityEngine_ParticleSystem_MainModule__get_startRotationXMultiplier_Injected(ref ParticleSystem.MainModule self) => Pc(self.m_ParticleSystem).RotX?.Scalar ?? 0f;
        public static void UnityEngine_ParticleSystem_MainModule__set_startRotationXMultiplier_Injected(ref ParticleSystem.MainModule self, float value) { var c = Pw(self.m_ParticleSystem); c.RotX = c.RotX?.Times(value) ?? PCurve.From(new ParticleSystem.MinMaxCurve(value)); }
        public static void UnityEngine_ParticleSystem_MainModule__get_startRotationY_Injected(ref ParticleSystem.MainModule self, out ParticleSystem.MinMaxCurve ret) => ret = ToCurve(Pc(self.m_ParticleSystem).RotY, 0f);
        public static void UnityEngine_ParticleSystem_MainModule__set_startRotationY_Injected(ref ParticleSystem.MainModule self, ref ParticleSystem.MinMaxCurve value) { var c = Pw(self.m_ParticleSystem); c.RotY = PCurve.From(value); }
        public static float UnityEngine_ParticleSystem_MainModule__get_startRotationYMultiplier_Injected(ref ParticleSystem.MainModule self) => Pc(self.m_ParticleSystem).RotY?.Scalar ?? 0f;
        public static void UnityEngine_ParticleSystem_MainModule__set_startRotationYMultiplier_Injected(ref ParticleSystem.MainModule self, float value) { var c = Pw(self.m_ParticleSystem); c.RotY = c.RotY?.Times(value) ?? PCurve.From(new ParticleSystem.MinMaxCurve(value)); }
        public static void UnityEngine_ParticleSystem_MainModule__get_startRotationZ_Injected(ref ParticleSystem.MainModule self, out ParticleSystem.MinMaxCurve ret) => ret = ToCurve(Pc(self.m_ParticleSystem).Rot, 0f);
        public static void UnityEngine_ParticleSystem_MainModule__set_startRotationZ_Injected(ref ParticleSystem.MainModule self, ref ParticleSystem.MinMaxCurve value) { var c = Pw(self.m_ParticleSystem); c.Rot = PCurve.From(value); }
        public static float UnityEngine_ParticleSystem_MainModule__get_startRotationZMultiplier_Injected(ref ParticleSystem.MainModule self) => Pc(self.m_ParticleSystem).Rot?.Scalar ?? 0f;
        public static void UnityEngine_ParticleSystem_MainModule__set_startRotationZMultiplier_Injected(ref ParticleSystem.MainModule self, float value) { var c = Pw(self.m_ParticleSystem); c.Rot = c.Rot?.Times(value) ?? PCurve.From(new ParticleSystem.MinMaxCurve(value)); }
        public static void UnityEngine_ParticleSystem_MainModule__get_gravityModifier_Injected(ref ParticleSystem.MainModule self, out ParticleSystem.MinMaxCurve ret) => ret = ToCurve(Pc(self.m_ParticleSystem).Gravity, 0f);
        public static void UnityEngine_ParticleSystem_MainModule__set_gravityModifier_Injected(ref ParticleSystem.MainModule self, ref ParticleSystem.MinMaxCurve value) { var c = Pw(self.m_ParticleSystem); c.Gravity = PCurve.From(value); }
        public static float UnityEngine_ParticleSystem_MainModule__get_gravityModifierMultiplier_Injected(ref ParticleSystem.MainModule self) => Pc(self.m_ParticleSystem).Gravity?.Scalar ?? 0f;
        public static void UnityEngine_ParticleSystem_MainModule__set_gravityModifierMultiplier_Injected(ref ParticleSystem.MainModule self, float value) { var c = Pw(self.m_ParticleSystem); c.Gravity = c.Gravity?.Times(value) ?? PCurve.From(new ParticleSystem.MinMaxCurve(value)); }
        public static void UnityEngine_ParticleSystem_MainModule__get_startColor_Injected(ref ParticleSystem.MainModule self, out ParticleSystem.MinMaxGradient ret) => ret = Pc(self.m_ParticleSystem).StartColor?.To() ?? new ParticleSystem.MinMaxGradient(Color.white);
        public static void UnityEngine_ParticleSystem_MainModule__set_startColor_Injected(ref ParticleSystem.MainModule self, ref ParticleSystem.MinMaxGradient value) { var c = Pw(self.m_ParticleSystem); c.StartColor = PColor.From(value); }

        // ------------------------------------------------------------ emission, shape, over lifetime

        public static bool UnityEngine_ParticleSystem_EmissionModule__get_enabled_Injected(ref ParticleSystem.EmissionModule self) => Pc(self.m_ParticleSystem).Emission;
        public static void UnityEngine_ParticleSystem_EmissionModule__set_enabled_Injected(ref ParticleSystem.EmissionModule self, bool value) { var c = Pw(self.m_ParticleSystem); c.Emission = value; }
        public static void UnityEngine_ParticleSystem_EmissionModule__get_rateOverTime_Injected(ref ParticleSystem.EmissionModule self, out ParticleSystem.MinMaxCurve ret) => ret = ToCurve(Pc(self.m_ParticleSystem).Rate, 0f);
        public static void UnityEngine_ParticleSystem_EmissionModule__set_rateOverTime_Injected(ref ParticleSystem.EmissionModule self, ref ParticleSystem.MinMaxCurve value) { var c = Pw(self.m_ParticleSystem); c.Rate = PCurve.From(value); }
        public static float UnityEngine_ParticleSystem_EmissionModule__get_rateOverTimeMultiplier_Injected(ref ParticleSystem.EmissionModule self) => Pc(self.m_ParticleSystem).Rate?.Scalar ?? 0f;
        public static void UnityEngine_ParticleSystem_EmissionModule__set_rateOverTimeMultiplier_Injected(ref ParticleSystem.EmissionModule self, float value) { var c = Pw(self.m_ParticleSystem); c.Rate = c.Rate?.Times(value) ?? PCurve.From(new ParticleSystem.MinMaxCurve(value)); }
        public static int UnityEngine_ParticleSystem_EmissionModule__get_burstCount_Injected(ref ParticleSystem.EmissionModule self) => Pc(self.m_ParticleSystem).Bursts.Length;
        public static bool UnityEngine_ParticleSystem_ShapeModule__get_enabled_Injected(ref ParticleSystem.ShapeModule self) => Pc(self.m_ParticleSystem).Shape;
        public static void UnityEngine_ParticleSystem_ShapeModule__set_enabled_Injected(ref ParticleSystem.ShapeModule self, bool value) { var c = Pw(self.m_ParticleSystem); c.Shape = value; }
        public static ParticleSystemShapeType UnityEngine_ParticleSystem_ShapeModule__get_shapeType_Injected(ref ParticleSystem.ShapeModule self) => (ParticleSystemShapeType)Pc(self.m_ParticleSystem).ShapeType;
        public static void UnityEngine_ParticleSystem_ShapeModule__set_shapeType_Injected(ref ParticleSystem.ShapeModule self, ParticleSystemShapeType value) { var c = Pw(self.m_ParticleSystem); c.ShapeType = (int)value; }
        public static float UnityEngine_ParticleSystem_ShapeModule__get_radius_Injected(ref ParticleSystem.ShapeModule self) => Pc(self.m_ParticleSystem).Radius;
        public static void UnityEngine_ParticleSystem_ShapeModule__set_radius_Injected(ref ParticleSystem.ShapeModule self, float value) { var c = Pw(self.m_ParticleSystem); c.Radius = value; }
        public static float UnityEngine_ParticleSystem_ShapeModule__get_radiusThickness_Injected(ref ParticleSystem.ShapeModule self) => Pc(self.m_ParticleSystem).RadiusThickness;
        public static void UnityEngine_ParticleSystem_ShapeModule__set_radiusThickness_Injected(ref ParticleSystem.ShapeModule self, float value) { var c = Pw(self.m_ParticleSystem); c.RadiusThickness = value; }
        public static float UnityEngine_ParticleSystem_ShapeModule__get_angle_Injected(ref ParticleSystem.ShapeModule self) => Pc(self.m_ParticleSystem).Angle;
        public static void UnityEngine_ParticleSystem_ShapeModule__set_angle_Injected(ref ParticleSystem.ShapeModule self, float value) { var c = Pw(self.m_ParticleSystem); c.Angle = value; }
        public static float UnityEngine_ParticleSystem_ShapeModule__get_length_Injected(ref ParticleSystem.ShapeModule self) => Pc(self.m_ParticleSystem).Length;
        public static void UnityEngine_ParticleSystem_ShapeModule__set_length_Injected(ref ParticleSystem.ShapeModule self, float value) { var c = Pw(self.m_ParticleSystem); c.Length = value; }
        public static float UnityEngine_ParticleSystem_ShapeModule__get_arc_Injected(ref ParticleSystem.ShapeModule self) => Pc(self.m_ParticleSystem).Arc;
        public static void UnityEngine_ParticleSystem_ShapeModule__set_arc_Injected(ref ParticleSystem.ShapeModule self, float value) { var c = Pw(self.m_ParticleSystem); c.Arc = value; }
        public static void UnityEngine_ParticleSystem_ShapeModule__get_position_Injected(ref ParticleSystem.ShapeModule self, out Vector3 ret) => ret = Pc(self.m_ParticleSystem).ShapePos;
        public static void UnityEngine_ParticleSystem_ShapeModule__set_position_Injected(ref ParticleSystem.ShapeModule self, ref Vector3 value) { var c = Pw(self.m_ParticleSystem); c.ShapePos = value; }
        public static void UnityEngine_ParticleSystem_ShapeModule__get_rotation_Injected(ref ParticleSystem.ShapeModule self, out Vector3 ret) => ret = Pc(self.m_ParticleSystem).ShapeRot.eulerAngles;
        public static void UnityEngine_ParticleSystem_ShapeModule__set_rotation_Injected(ref ParticleSystem.ShapeModule self, ref Vector3 value) { var c = Pw(self.m_ParticleSystem); c.ShapeRot = Quaternion.Euler(value); }
        public static void UnityEngine_ParticleSystem_ShapeModule__get_scale_Injected(ref ParticleSystem.ShapeModule self, out Vector3 ret) => ret = Pc(self.m_ParticleSystem).ShapeScale;
        public static void UnityEngine_ParticleSystem_ShapeModule__set_scale_Injected(ref ParticleSystem.ShapeModule self, ref Vector3 value) { var c = Pw(self.m_ParticleSystem); c.ShapeScale = value; }
        public static bool UnityEngine_ParticleSystem_VelocityOverLifetimeModule__get_enabled_Injected(ref ParticleSystem.VelocityOverLifetimeModule self) => Pc(self.m_ParticleSystem).VelOn;
        public static void UnityEngine_ParticleSystem_VelocityOverLifetimeModule__set_enabled_Injected(ref ParticleSystem.VelocityOverLifetimeModule self, bool value) { var c = Pw(self.m_ParticleSystem); c.VelOn = value; }
        public static void UnityEngine_ParticleSystem_VelocityOverLifetimeModule__get_x_Injected(ref ParticleSystem.VelocityOverLifetimeModule self, out ParticleSystem.MinMaxCurve ret) => ret = ToCurve(Pc(self.m_ParticleSystem).VelX, 0f);
        public static void UnityEngine_ParticleSystem_VelocityOverLifetimeModule__set_x_Injected(ref ParticleSystem.VelocityOverLifetimeModule self, ref ParticleSystem.MinMaxCurve value) { var c = Pw(self.m_ParticleSystem); c.VelX = PCurve.From(value); }
        public static float UnityEngine_ParticleSystem_VelocityOverLifetimeModule__get_xMultiplier_Injected(ref ParticleSystem.VelocityOverLifetimeModule self) => Pc(self.m_ParticleSystem).VelX?.Scalar ?? 0f;
        public static void UnityEngine_ParticleSystem_VelocityOverLifetimeModule__set_xMultiplier_Injected(ref ParticleSystem.VelocityOverLifetimeModule self, float value) { var c = Pw(self.m_ParticleSystem); c.VelX = c.VelX?.Times(value) ?? PCurve.From(new ParticleSystem.MinMaxCurve(value)); }
        public static void UnityEngine_ParticleSystem_VelocityOverLifetimeModule__get_y_Injected(ref ParticleSystem.VelocityOverLifetimeModule self, out ParticleSystem.MinMaxCurve ret) => ret = ToCurve(Pc(self.m_ParticleSystem).VelY, 0f);
        public static void UnityEngine_ParticleSystem_VelocityOverLifetimeModule__set_y_Injected(ref ParticleSystem.VelocityOverLifetimeModule self, ref ParticleSystem.MinMaxCurve value) { var c = Pw(self.m_ParticleSystem); c.VelY = PCurve.From(value); }
        public static float UnityEngine_ParticleSystem_VelocityOverLifetimeModule__get_yMultiplier_Injected(ref ParticleSystem.VelocityOverLifetimeModule self) => Pc(self.m_ParticleSystem).VelY?.Scalar ?? 0f;
        public static void UnityEngine_ParticleSystem_VelocityOverLifetimeModule__set_yMultiplier_Injected(ref ParticleSystem.VelocityOverLifetimeModule self, float value) { var c = Pw(self.m_ParticleSystem); c.VelY = c.VelY?.Times(value) ?? PCurve.From(new ParticleSystem.MinMaxCurve(value)); }
        public static void UnityEngine_ParticleSystem_VelocityOverLifetimeModule__get_z_Injected(ref ParticleSystem.VelocityOverLifetimeModule self, out ParticleSystem.MinMaxCurve ret) => ret = ToCurve(Pc(self.m_ParticleSystem).VelZ, 0f);
        public static void UnityEngine_ParticleSystem_VelocityOverLifetimeModule__set_z_Injected(ref ParticleSystem.VelocityOverLifetimeModule self, ref ParticleSystem.MinMaxCurve value) { var c = Pw(self.m_ParticleSystem); c.VelZ = PCurve.From(value); }
        public static float UnityEngine_ParticleSystem_VelocityOverLifetimeModule__get_zMultiplier_Injected(ref ParticleSystem.VelocityOverLifetimeModule self) => Pc(self.m_ParticleSystem).VelZ?.Scalar ?? 0f;
        public static void UnityEngine_ParticleSystem_VelocityOverLifetimeModule__set_zMultiplier_Injected(ref ParticleSystem.VelocityOverLifetimeModule self, float value) { var c = Pw(self.m_ParticleSystem); c.VelZ = c.VelZ?.Times(value) ?? PCurve.From(new ParticleSystem.MinMaxCurve(value)); }
        public static bool UnityEngine_ParticleSystem_ColorOverLifetimeModule__get_enabled_Injected(ref ParticleSystem.ColorOverLifetimeModule self) => Pc(self.m_ParticleSystem).ColorOn;
        public static void UnityEngine_ParticleSystem_ColorOverLifetimeModule__set_enabled_Injected(ref ParticleSystem.ColorOverLifetimeModule self, bool value) { var c = Pw(self.m_ParticleSystem); c.ColorOn = value; }
        public static void UnityEngine_ParticleSystem_ColorOverLifetimeModule__get_color_Injected(ref ParticleSystem.ColorOverLifetimeModule self, out ParticleSystem.MinMaxGradient ret) => ret = Pc(self.m_ParticleSystem).ColorOver?.To() ?? new ParticleSystem.MinMaxGradient(Color.white);
        public static void UnityEngine_ParticleSystem_ColorOverLifetimeModule__set_color_Injected(ref ParticleSystem.ColorOverLifetimeModule self, ref ParticleSystem.MinMaxGradient value) { var c = Pw(self.m_ParticleSystem); c.ColorOver = PColor.From(value); }
        public static bool UnityEngine_ParticleSystem_SizeOverLifetimeModule__get_enabled_Injected(ref ParticleSystem.SizeOverLifetimeModule self) => Pc(self.m_ParticleSystem).SizeOn;
        public static void UnityEngine_ParticleSystem_SizeOverLifetimeModule__set_enabled_Injected(ref ParticleSystem.SizeOverLifetimeModule self, bool value) { var c = Pw(self.m_ParticleSystem); c.SizeOn = value; c.Bound(); }
        public static void UnityEngine_ParticleSystem_SizeOverLifetimeModule__get_size_Injected(ref ParticleSystem.SizeOverLifetimeModule self, out ParticleSystem.MinMaxCurve ret) => ret = ToCurve(Pc(self.m_ParticleSystem).SizeCurve, 1f);
        public static void UnityEngine_ParticleSystem_SizeOverLifetimeModule__set_size_Injected(ref ParticleSystem.SizeOverLifetimeModule self, ref ParticleSystem.MinMaxCurve value) { var c = Pw(self.m_ParticleSystem); c.SizeCurve = PCurve.From(value); c.Bound(); }
        public static float UnityEngine_ParticleSystem_SizeOverLifetimeModule__get_sizeMultiplier_Injected(ref ParticleSystem.SizeOverLifetimeModule self) => Pc(self.m_ParticleSystem).SizeCurve?.Scalar ?? 1f;
        public static void UnityEngine_ParticleSystem_SizeOverLifetimeModule__set_sizeMultiplier_Injected(ref ParticleSystem.SizeOverLifetimeModule self, float value) { var c = Pw(self.m_ParticleSystem); c.SizeCurve = c.SizeCurve?.Times(value) ?? PCurve.From(new ParticleSystem.MinMaxCurve(value)); c.Bound(); }
        public static bool UnityEngine_ParticleSystem_TextureSheetAnimationModule__get_enabled_Injected(ref ParticleSystem.TextureSheetAnimationModule self) => Pc(self.m_ParticleSystem).UvOn;
        // sub-emitters and trails aren't made by this engine: off to scripts, as they are drawn
        public static bool UnityEngine_ParticleSystem_SubEmittersModule__get_enabled_Injected(ref ParticleSystem.SubEmittersModule self) => false;
        public static bool UnityEngine_ParticleSystem_TrailModule__get_enabled_Injected(ref ParticleSystem.TrailModule self) => false;

        // ------------------------------------------------------------ emission by script, the particles themselves

        public static void UnityEngine_ParticleSystem__Emit_Injected(ParticleSystem self, ref ParticleSystem.EmitParams emitParams, int count)
        {
            if (Objects.Of(self) is NParticleSystem p && p.GameObject != null && p.GameObject.ActiveInHierarchy) p.Emit(count, 0f, ref emitParams, true);
        }

        public static void UnityEngine_ParticleSystem__Simulate(ParticleSystem self, float t, bool withChildren, bool restart, bool fixedTimeStep)
        {
            var n = Objects.Of(self) as NParticleSystem;
            if (n != null) Particles.Simulate(n, t, withChildren, restart);
        }

        public static int UnityEngine_ParticleSystem__GetParticles(ParticleSystem self, ParticleSystem.Particle[] particles, int size, int offset)
        {
            if (!(Objects.Of(self) is NParticleSystem p) || particles == null) return 0;
            int n = Math.Min(p.Count - offset, Math.Min(particles.Length, size < 0 ? int.MaxValue : size));
            for (int i = 0; i < n; i++)
            {
                ref var s = ref p.P[offset + i];
                particles[i] = new ParticleSystem.Particle
                {
                    m_Position = s.Pos, m_Velocity = s.Vel, m_InitialVelocity = s.Vel, m_Rotation = new Vector3(s.Rot3.x, s.Rot3.y, s.Rot),
                    m_StartSize = new Vector3(s.Size, s.SizeY, s.SizeZ), m_StartColor = s.Color, m_AxisOfRotation = Vector3.up,
                    m_StartLifetime = s.Life, m_Lifetime = s.Life - s.Age,
                    m_RandomSeed = BitConverter.SingleToUInt32Bits(s.Rnd), m_ParentRandomSeed = BitConverter.SingleToUInt32Bits(s.Rnd2), m_MeshIndex = s.Row,
                };
            }
            return Math.Max(0, n);
        }

        public static void UnityEngine_ParticleSystem__SetParticles(ParticleSystem self, ParticleSystem.Particle[] particles, int size, int offset)
        {
            if (!(Objects.Of(self) is NParticleSystem p)) return;
            int n = particles == null ? 0 : Math.Min(particles.Length, size < 0 ? int.MaxValue : size);
            n = Math.Min(n, p.Config.MaxParticles - offset);
            if (n < 0) return;
            p.Reserve(offset + n);
            for (int i = 0; i < n; i++)
            {
                ref var s = ref particles[i];
                float r = BitConverter.UInt32BitsToSingle(s.m_RandomSeed), r2 = BitConverter.UInt32BitsToSingle(s.m_ParentRandomSeed);
                p.P[offset + i] = new PParticle
                {
                    Pos = s.m_Position, Vel = s.m_Velocity, Rot3 = new Vector3(s.m_Rotation.x, s.m_Rotation.y, 0f), Rot = s.m_Rotation.z,
                    Size = s.m_StartSize.x, SizeY = s.m_StartSize.y, SizeZ = s.m_StartSize.z, Color = s.m_StartColor,
                    Life = s.m_StartLifetime, Age = s.m_StartLifetime - s.m_Lifetime,
                    // the seeds GetParticles gave are the particle's own random numbers; a script's own seed isn't one
                    Rnd = r >= 0f && r < 1f ? r : p.Rand(), Rnd2 = r2 >= 0f && r2 < 1f ? r2 : p.Rand(), Row = Math.Max(0, s.m_MeshIndex),
                };
            }
            p.Count = offset + n;
            p.Rebound();
        }
    }
}
