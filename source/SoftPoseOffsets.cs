using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.Havok.Animation.Rig;

namespace GrabbySlappy;

// Zero in every field leaves the normal soft pose alone.
public struct SoftBoneOffset {
    public Vector3 PositionCm, RotationDegrees, ScaleChangePercent;
}

public sealed partial class Plugin {
    // Local to the edited character. Never use our corrections on a remote pair by default.
    private Settings? CustomSoftPoseFor(nint actor) {
        if(SceneMode && gposeSettings.TryGetValue(actor, out var own)) return own.PenisSoftPoseOn ? own : null;
        return mainConfig.PenisSoftPoseOn && MineFor(actor) ? mainConfig : null;
    }

    // Also used when recovering the original length for the tip estimate.
    private static float SoftLengthAt(Settings? settings, float eased) {
        var target = settings != null && float.IsFinite(settings.PenisSoftLength)
            ? Math.Clamp(settings.PenisSoftLength, 25f, 100f) / 100f : SoftLength;
        return 1f - (1f - target) * eased;
    }

    private static unsafe (Vector3 Up, Vector3 Forward) SoftPoseAxes(Body body, hkaPose* pose) {
        int hips = BoneIndex(body, pose, "j_kosi"), chest = BoneIndex(body, pose, "j_sebo_b");
        var up = Vector3.UnitY;
        if(hips >= 0 && chest >= 0 && Read(pose, hips, out var a, out _) && Read(pose, chest, out var b, out _))
            up = SafeNormal(b - a, Vector3.UnitY);
        return (up, SafeNormal(Vector3.UnitZ - up * Vector3.Dot(up, Vector3.UnitZ), Vector3.UnitZ));
    }

    // After swing and clearance, before grip sampling. Edit each model transform independently:
    // moving C doesn't drag D-F, and the spring directions remain the solver's own.
    private static unsafe void ApplySoftOffsets(Body body, hkaPose* pose, SoftBoneOffset[] offsets, float eased) {
        var (up, forward) = SoftPoseAxes(body, pose);
        var side = SafeNormal(Vector3.Cross(up, forward), Vector3.UnitX);
        for(var i = 0; i < ErectBones.Length && i < offsets.Length; i++) {
            var edit = offsets[i];
            if(edit.PositionCm == Vector3.Zero && edit.RotationDegrees == Vector3.Zero && edit.ScaleChangePercent == Vector3.Zero) continue;
            var bone = BoneAt(pose, BoneIndex(body, pose, ErectBones[i]), hkaPose.PropagateOrNot.DontPropagate);
            if(bone == null) continue;
            var cm = Limited(edit.PositionCm, -5f, 5f);
            var delta = (side * cm.X + up * cm.Y + forward * cm.Z) * (0.01f * eased);
            bone->Translation.X += delta.X; bone->Translation.Y += delta.Y; bone->Translation.Z += delta.Z;
            if(edit.RotationDegrees != Vector3.Zero) {
                var r = Limited(edit.RotationDegrees, -180f, 180f) * (MathF.PI / 180f);
                var turn = Quaternion.CreateFromYawPitchRoll(r.Y, r.X, r.Z);
                var current = new Quaternion(bone->Rotation.X, bone->Rotation.Y, bone->Rotation.Z, bone->Rotation.W);
                var q = Quaternion.Normalize(current * Quaternion.Slerp(Quaternion.Identity, turn, eased));
                if(float.IsFinite(q.LengthSquared())) {
                    bone->Rotation.X = q.X; bone->Rotation.Y = q.Y; bone->Rotation.Z = q.Z; bone->Rotation.W = q.W;
                }
            }
            var scale = Vector3.One + Limited(edit.ScaleChangePercent, -90f, 200f) * (0.01f * eased);
            bone->Scale.X *= scale.X; bone->Scale.Y *= scale.Y; bone->Scale.Z *= scale.Z;
        }

        static Vector3 Limited(Vector3 v, float min, float max) =>
            float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z)
                ? Vector3.Clamp(v, new Vector3(min), new Vector3(max)) : Vector3.Zero;
    }

    private sealed partial class OptionsWindow {
        private static readonly string[] SoftBoneNames = { "A (base)", "B", "C", "D", "E", "F (tip)" };
        private int softBone;

        private bool SoftPoseEditor(Settings config) {
            var changed = UiToggle("Custom soft pose", ref config.PenisSoftPoseOn);
            if(ImGui.IsItemHovered()) PluginTip.Text("Adjust length and individual bones locally. Turn off to keep your edits but use the default length and pose.");
            if(!config.PenisSoftPoseOn) return changed;

            ImGui.SameLine();
            ImGui.TextUnformatted("Reset all bones");
            changed |= plugin.ResetIcon("PenisSoftPose");
            changed |= Slider("Chain length", ref config.PenisSoftLength, 25f, 100f, "%.1f%%",
                "Percentage of the original bone spacing, before swing. Default 55%.");
            changed |= plugin.ResetIcon("PenisSoftLength");
            ImGui.SetNextItemWidth(200 * Scale);
            ImGui.Combo("Bone", ref softBone, SoftBoneNames, SoftBoneNames.Length);
            var offsets = config.PenisSoftPose;
            var edit = offsets != null && softBone < offsets.Length ? offsets[softBone] : default;
            ImGui.SameLine();
            ImGui.TextUnformatted("Reset bone");
            var reset = plugin.ResetArrow("##softResetBone", edit.Equals(default(SoftBoneOffset)));
            if(reset) edit = default;

            ImGui.TextWrapped("Move this bone only, after swing. Rotation and scale use its own axes.");
            var edited = BoneSlider("Side", ref edit.PositionCm.X, -5, 5, "%.2f cm");
            edited |= BoneSlider("Up / down", ref edit.PositionCm.Y, -5, 5, "%.2f cm");
            edited |= BoneSlider("Out / in", ref edit.PositionCm.Z, -5, 5, "%.2f cm");
            edited |= BoneSlider("Rotation X", ref edit.RotationDegrees.X, -180, 180, "%.1f°");
            edited |= BoneSlider("Rotation Y", ref edit.RotationDegrees.Y, -180, 180, "%.1f°");
            edited |= BoneSlider("Rotation Z", ref edit.RotationDegrees.Z, -180, 180, "%.1f°");
            var scale = edit.ScaleChangePercent + new Vector3(100f);
            edited |= BoneSlider("Scale X", ref scale.X, 10, 300, "%.1f%%", 100f);
            edited |= BoneSlider("Scale Y", ref scale.Y, 10, 300, "%.1f%%", 100f);
            edited |= BoneSlider("Scale Z", ref scale.Z, 10, 300, "%.1f%%", 100f);
            if(edited || reset) {
                // Publish a complete edit to the render thread, including when a preset has a short array.
                var next = new SoftBoneOffset[ErectBones.Length];
                if(offsets != null) Array.Copy(offsets, next, Math.Min(offsets.Length, next.Length));
                edit.ScaleChangePercent = scale - new Vector3(100f);
                next[softBone] = edit;
                config.PenisSoftPose = next;
                changed = true;
            }
            return changed;

            bool BoneSlider(string label, ref float value, float min, float max, string format, float initial = 0f) {
                var moved = Slider(label, ref value, min, max, format);
                if(!plugin.ResetArrow("##softReset" + label, value == initial)) return moved;
                value = initial;
                return true;
            }

            static bool Slider(string label, ref float value, float min, float max, string format, string? detail = null) {
                ImGui.SetNextItemWidth(220 * Scale);
                var input = value;
                var moved = ImGui.SliderFloat(label, ref input, min, max, format, ImGuiSliderFlags.AlwaysClamp);
                if(ImGui.IsItemHovered()) PluginTip.Show(null, detail, ("Type a number", "Ctrl + LMB"));
                if(!moved || !float.IsFinite(input)) return false;
                value = input;
                return true;
            }
        }
    }
}
