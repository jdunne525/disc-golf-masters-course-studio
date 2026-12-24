using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace DgmCustomCourses;

// Optional Unity members, resolved at runtime.
//
// BepInEx generates the interop assemblies from the game binary, and this game's build does not
// answer every member Unity's own reference assemblies carry: Rigidbody.velocity became
// linearVelocity, Renderer.lightmapIndex and its lightmap siblings went away, LODGroup's fade
// settings and SetLODs are not generated, Font.CreateDynamicFontFromOSFont and the four-argument
// RenderTexture.GetTemporary are not generated, TerrainData.detailPrototypes has no setter.
//
// A call to a member the generation did not produce throws System.MissingMethodException when the
// CALLING method is compiled, before its try block, so no catch can see it and a patch on a Unity
// message takes the game's own code down with it. Every member here is looked up by name at
// runtime, once, and reported once: an absent member means the feature is skipped, not that the
// game is broken.
internal static class UnityMember
{
    private static readonly Dictionary<string, MemberInfo> Found = new();
    private static readonly HashSet<string> Absent = new();
    private static readonly HashSet<string> Reported = new();

    // Look up a property or field by name on the target's type, or a static member on a type.
    private static MemberInfo Resolve(Type type, string name)
    {
        if (type == null || string.IsNullOrEmpty(name))
            return null;

        var key = type.FullName + "." + name;
        if (Found.TryGetValue(key, out var cached))
            return cached;

        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic |
                                   BindingFlags.Instance | BindingFlags.Static |
                                   BindingFlags.FlattenHierarchy;
        MemberInfo found = type.GetProperty(name, flags);
        if (found == null)
            found = type.GetField(name, flags);
        Found[key] = found;
        if (found == null)
            Absent.Add(key);
        return found;
    }

    private static void ReportAbsent(string key, string use)
    {
        if (!Reported.Add(key))
            return;
        try
        {
            Plugin.LogSource?.LogInfo($"{key} is not answered by this build's interop; {use} is skipped.");
        }
        catch
        {
            // A log line is never worth losing a patch over.
        }
    }

    public static bool Has(object target, string name)
    {
        if (target == null)
            return false;
        return Resolve(target.GetType(), name) != null;
    }

    public static bool Has(Type type, string name) => Resolve(type, name) != null;

    public static T Get<T>(object target, string name, string use = "this adjustment")
    {
        if (target == null)
            return default;

        var member = Resolve(target.GetType(), name);
        if (member == null)
        {
            ReportAbsent(target.GetType().FullName + "." + name, use);
            return default;
        }

        try
        {
            var value = member is PropertyInfo property
                ? property.GetValue(target)
                : ((FieldInfo)member).GetValue(target);
            if (value == null)
                return default;
            return value is T typed ? typed : (T)Convert.ChangeType(value, typeof(T));
        }
        catch (Exception ex)
        {
            Plugin.LogSource?.LogWarning($"Could not read {target.GetType().Name}.{name}: {ex.Message}");
            return default;
        }
    }

    public static bool Set(object target, string name, object value, string use = "this adjustment")
    {
        if (target == null)
            return false;

        var member = Resolve(target.GetType(), name);
        if (member == null)
        {
            ReportAbsent(target.GetType().FullName + "." + name, use);
            return false;
        }

        try
        {
            if (member is PropertyInfo property && property.CanWrite)
                property.SetValue(target, value);
            else if (member is FieldInfo field)
                field.SetValue(target, value);
            else
            {
                ReportAbsent(target.GetType().FullName + "." + name + " (write)", use);
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            Plugin.LogSource?.LogWarning($"Could not write {target.GetType().Name}.{name}: {ex.Message}");
            return false;
        }
    }

    public static bool Call(object target, string name, params object[] args)
    {
        if (target == null)
            return false;

        var type = target.GetType();
        MethodInfo method = FindMethod(type, name, args, false);
        if (method == null)
        {
            ReportAbsent(type.FullName + "." + name + "()", "this adjustment");
            return false;
        }

        try
        {
            method.Invoke(target, ArgsFor(method, args));
            return true;
        }
        catch (Exception ex)
        {
            Plugin.LogSource?.LogWarning($"Could not call {type.Name}.{name}(): {ex.Message}");
            return false;
        }
    }

    // A member call whose return value is the point. Resolved by name like Call, so a build that does
    // not answer the member is reported once and the feature is skipped rather than throwing.
    public static T CallValue<T>(object target, string name, params object[] args)
    {
        if (target == null)
            return default;

        var type = target.GetType();
        MethodInfo method = FindMethod(type, name, args, false);
        if (method == null)
        {
            ReportAbsent(type.FullName + "." + name + "()", "this adjustment");
            return default;
        }

        try
        {
            var value = method.Invoke(target, ArgsFor(method, args));
            return value is T typed ? typed : default;
        }
        catch (Exception ex)
        {
            Plugin.LogSource?.LogWarning($"Could not call {type.Name}.{name}(): {ex.Message}");
            return default;
        }
    }

    public static bool CallStatic(Type type, string name, params object[] args)
    {
        MethodInfo method = FindMethod(type, name, args, true);
        if (method == null)
        {
            ReportAbsent(type.FullName + "." + name + "()", "this adjustment");
            return false;
        }

        try
        {
            method.Invoke(null, ArgsFor(method, args));
            return true;
        }
        catch (Exception ex)
        {
            Plugin.LogSource?.LogWarning($"Could not call {type.Name}.{name}(): {ex.Message}");
            return false;
        }
    }

    public static T CallStatic<T>(Type type, string name, params object[] args)
    {
        MethodInfo method = FindMethod(type, name, args, true);
        if (method == null)
        {
            ReportAbsent(type.FullName + "." + name + "()", "this adjustment");
            return default;
        }

        try
        {
            var value = method.Invoke(null, ArgsFor(method, args));
            return value is T typed ? typed : default;
        }
        catch (Exception ex)
        {
            Plugin.LogSource?.LogWarning($"Could not call {type.Name}.{name}(): {ex.Message}");
            return default;
        }
    }

    public static T GetStatic<T>(Type type, string name, string use = "this adjustment")
    {
        var member = Resolve(type, name);
        if (member == null)
        {
            ReportAbsent(type.FullName + "." + name, use);
            return default;
        }

        try
        {
            var value = member is PropertyInfo property ? property.GetValue(null) : ((FieldInfo)member).GetValue(null);
            return value is T typed ? typed : default;
        }
        catch (Exception ex)
        {
            Plugin.LogSource?.LogWarning($"Could not read {type.Name}.{name}: {ex.Message}");
            return default;
        }
    }

    public static bool SetStatic(Type type, string name, object value, string use = "this adjustment")
    {
        var member = Resolve(type, name);
        if (member == null)
        {
            ReportAbsent(type.FullName + "." + name, use);
            return false;
        }

        try
        {
            if (member is PropertyInfo property && property.CanWrite)
                property.SetValue(null, value);
            else if (member is FieldInfo field)
                field.SetValue(null, value);
            else
                return false;
            return true;
        }
        catch (Exception ex)
        {
            Plugin.LogSource?.LogWarning($"Could not write {type.Name}.{name}: {ex.Message}");
            return false;
        }
    }

    // il2cpp interop methods need their argument types spelled; a plain params array carries the
    // boxed runtime types, which are right for value types but not for null arguments.
    private static object[] ArgsFor(MethodInfo method, object[] args)
    {
        var parameters = method.GetParameters();
        if (parameters.Length != args.Length)
            throw new TargetParameterCountException();
        return args;
    }

    // One name can carry several overloads - Unity 6's Mesh.RecalculateBounds() and
    // RecalculateBounds(RecalculateBoundsOptions) among them - and Type.GetMethod(name) answers
    // that with an ArgumentException, "Ambiguous match found", instead of choosing one. That is what
    // killed the waterline ground-collision cut, so the overload the arguments actually fit is picked
    // here; nothing matches when no overload takes this argument list.
    private static MethodInfo FindMethod(Type type, string name, object[] args, bool staticOnly)
    {
        if (type == null || string.IsNullOrEmpty(name))
            return null;

        var flags = BindingFlags.Public | BindingFlags.NonPublic |
                    (staticOnly ? BindingFlags.Static : BindingFlags.Instance) |
                    BindingFlags.FlattenHierarchy;
        var argCount = args?.Length ?? 0;
        MethodInfo best = null;
        try
        {
            foreach (var method in type.GetMethods(flags))
            {
                if (!string.Equals(method.Name, name, StringComparison.Ordinal)) continue;
                if (method.IsStatic != staticOnly) continue;
                var parameters = method.GetParameters();
                if (parameters.Length != argCount) continue;
                if (!ArgsFit(parameters, args)) continue;
                if (best == null || parameters.Length < best.GetParameters().Length) best = method;
            }
        }
        catch
        {
            // A type this interop cannot enumerate is reported as absent, not as an error.
            return null;
        }
        return best;
    }

    private static bool ArgsFit(ParameterInfo[] parameters, object[] args)
    {
        for (var i = 0; i < parameters.Length; i++)
        {
            var arg = args[i];
            var parameterType = parameters[i].ParameterType;
            if (arg == null)
            {
                if (parameterType.IsValueType) return false;
                continue;
            }
            if (parameterType.IsInstanceOfType(arg)) continue;
            // A boxed number the interop spells differently, an int handed to a float parameter.
            if (arg is IConvertible && typeof(IConvertible).IsAssignableFrom(parameterType)) continue;
            return false;
        }
        return true;
    }
}

internal static class UnityMath
{
    // Mathf.Rad2Deg is a compile-time constant in Unity's own assemblies and is not generated into
    // this build's interop. The number is the number.
    public const float Rad2Deg = 57.295779513082320876798154814105f;
    public const float Deg2Rad = 0.01745329251994329576923690768489f;
}

internal static class UnityRenderTexture
{
    // RenderTexture.GetTemporary(int,int,int,RenderTextureFormat) is not generated in this build's
    // interop; other shapes are. Ask for whatever this build answers, and say so once when none fits.
    public static RenderTexture GetTemporary(int width, int height, int depth, RenderTextureFormat format)
    {
        var overloads = typeof(RenderTexture).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => m.Name == "GetTemporary")
            .ToList();

        foreach (var overload in overloads)
        {
            var parameters = overload.GetParameters();
            if (parameters.Length == 4 && parameters[3].ParameterType == typeof(RenderTextureFormat))
                return Invoke(overload, width, height, depth, format);
        }

        foreach (var overload in overloads)
        {
            var parameters = overload.GetParameters();
            if (parameters.Length == 5 && parameters[3].ParameterType == typeof(RenderTextureFormat) &&
                parameters[4].ParameterType == typeof(RenderTextureReadWrite))
                return Invoke(overload, width, height, depth, format, RenderTextureReadWrite.Default);
        }

        Plugin.LogSource?.LogInfo(
            "RenderTexture.GetTemporary(int,int,int,RenderTextureFormat) is not answered by this build; " +
            "the preview is drawn to a texture this mod owns instead.");
        return null;
    }

    private static RenderTexture Invoke(MethodInfo method, params object[] args)
    {
        try
        {
            return method.Invoke(null, args) as RenderTexture;
        }
        catch (Exception ex)
        {
            Plugin.LogSource?.LogWarning($"Could not take a temporary render texture: {ex.Message}");
            return null;
        }
    }
}

internal static class UnityFont
{
    // Font.CreateDynamicFontFromOSFont(string,int) is not generated in this build's interop.
    public static Font CreateDynamicFontFromOSFont(string name, int size)
    {
        var method = typeof(Font).GetMethod("CreateDynamicFontFromOSFont",
            BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string), typeof(int) }, null);
        if (method == null)
        {
            Plugin.LogSource?.LogInfo("Font.CreateDynamicFontFromOSFont is not answered by this build; the loading overlay uses the game's font.");
            return null;
        }

        try
        {
            return method.Invoke(null, new object[] { name, size }) as Font;
        }
        catch (Exception ex)
        {
            Plugin.LogSource?.LogWarning($"Could not create an operating-system font: {ex.Message}");
            return null;
        }
    }
}
