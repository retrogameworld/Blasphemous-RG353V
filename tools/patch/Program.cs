// blas43: Blasphemous at 4:3 (640x480) instead of 16:9 (640x360) (the forms: see class P).
// The game draws its world and its UI into 640x360 render textures (ScreenManager.InitializeRenderTexture), shows
// them on two quads seen by a "virtual" camera fitted to the screen (FitScreenCamera: 640/360), and its world camera
// (ProCamera2DPixelPerfect) sizes itself from its target texture's pixel height. So: the world's texture 640 x <height>
// and its quad stretched in height by <height>/360 once the textures are made; the UI stays 640x360 in the middle.
using System;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

// Two forms:
//   blas43 <Managed folder> <out folder> [height] ...   the port's setup (port.toml files.assembly_patches): reads
//       <Managed>/Assembly-CSharp.dll (the game's original), writes <out>/Assembly-CSharp.dll at whatever length it
//       comes to (pmu packs it into the APK, then asmpatch patches it again); prints "ok   ..." lines, and a
//       "FAIL ..." line with a non-zero exit when the code it patches is not there (a game update), so the setup stops.
//   blas43 <Assembly-CSharp.dll in> <out file> [height] ...   by hand, for an APK already installed: the output keeps
//       the input's exact length (step 8), for apkput.py to overwrite the APK's entry in place.
class P
{
    static int Main(string[] a)
    {
        if (a.Length >= 2 && System.IO.Directory.Exists(a[0]))
        {
            const string dll = "Assembly-CSharp.dll";
            try
            {
                System.IO.Directory.CreateDirectory(a[1]);
                return Run(new[] { System.IO.Path.Combine(a[0], dll), System.IO.Path.Combine(a[1], dll) }.Concat(a.Skip(2)).ToArray(), true);
            }
            catch (Exception e) { Console.WriteLine("FAIL blas43: " + dll + ": " + e.Message); return 1; }
        }
        return Run(a, false);
    }

    static int Run(string[] a, bool setup)
    {
        if (a.Length < 2) { Console.Error.WriteLine("usage: blas43 <Assembly-CSharp.dll> <out> [height (480)]"); return 2; }
        int h = a.Length > 2 ? int.Parse(a[2]) : 480;
        bool all = !(a.Length > 3 && a[3] == "world");   // "world": only the world 4:3, the UI left at 640x360
        var res = new DefaultAssemblyResolver();
        res.AddSearchDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(a[0])));
        var asm = AssemblyDefinition.ReadAssembly(a[0], new ReaderParameters { AssemblyResolver = res });
        var m = asm.MainModule;
        var sm = m.GetType("Framework.Managers.ScreenManager") ?? throw new Exception("no ScreenManager");
        MethodDefinition M(string n) => sm.Methods.Single(x => x.Name == n);

        int changed = 0;
        // 1. the world's texture only: the first new RenderTexture(640, 360, 0) ("Game Texture"). The UI's stays
        //    640x360 on its own quad: the game parks hidden UI (the achievement pop-up) just outside the 16:9 frame,
        //    which a taller UI texture shows. The fit (FitScreenCamera) stays the 16:9 one: on a 4:3 panel it is
        //    width-limited either way.
        //    With "all" (the default) both textures: the UI's full-screen fades and loading screens then cover the whole
        //    4:3 screen (at 640x360 the world showed above and below them), the HUD sits at the screen's edges, and
        //    the achievement pop-up's parking place is moved out of sight (step 5).
        foreach (var i in M("InitializeRenderTexture").Body.Instructions)
            if (i.OpCode == OpCodes.Ldc_I4 && (int)i.Operand == 360) { i.Operand = h; changed++; if (!all) break; }
        if (changed != (all ? 2 : 1)) throw new Exception($"expected the textures' heights, changed {changed}");

        // references the module already has: Component.get_transform, Transform.get/set_localScale, Vector3.y
        var refs = m.GetMemberReferences().ToList();
        MethodReference MR(string full) => (MethodReference)refs.First(r => r is MethodReference && r.FullName == full);
        var getTransform = MR("UnityEngine.Transform UnityEngine.Component::get_transform()");
        var getScale = MR("UnityEngine.Vector3 UnityEngine.Transform::get_localScale()");
        var setScale = MR("System.Void UnityEngine.Transform::set_localScale(UnityEngine.Vector3)");
        var fieldY = (FieldReference)refs.First(r => r is FieldReference && r.FullName == "System.Single UnityEngine.Vector3::y");
        var camMgr = m.GetType("Gameplay.GameControllers.Camera.CameraManager") ?? throw new Exception("no CameraManager");
        var rendererType = camMgr.Fields.Single(f => f.Name == "gameQuadRenderer").FieldType;

        // 3. a helper: static void UaStretchQuad(Renderer r) { var t = r.transform; var v = t.localScale; v.y *= k; t.localScale = v; }
        var helper = new MethodDefinition("UaStretchQuad", MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig, m.TypeSystem.Void);
        helper.Parameters.Add(new ParameterDefinition("r", ParameterAttributes.None, rendererType));
        var vT = new VariableDefinition(getTransform.ReturnType); var vV = new VariableDefinition(getScale.ReturnType);
        helper.Body.Variables.Add(vT); helper.Body.Variables.Add(vV);
        var il = helper.Body.GetILProcessor();
        il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Callvirt, getTransform); il.Emit(OpCodes.Stloc, vT);
        il.Emit(OpCodes.Ldloc, vT); il.Emit(OpCodes.Callvirt, getScale); il.Emit(OpCodes.Stloc, vV);
        il.Emit(OpCodes.Ldloca, vV); il.Emit(OpCodes.Ldloca, vV); il.Emit(OpCodes.Ldfld, fieldY);
        il.Emit(OpCodes.Ldc_R4, h / 360f); il.Emit(OpCodes.Mul); il.Emit(OpCodes.Stfld, fieldY);
        il.Emit(OpCodes.Ldloc, vT); il.Emit(OpCodes.Ldloc, vV); il.Emit(OpCodes.Callvirt, setScale);
        il.Emit(OpCodes.Ret);
        sm.Methods.Add(helper);

        // 4. at the end of InitializeRenderTexture: stretch both quads (the same CameraManager the method reads)
        var irt = M("InitializeRenderTexture");
        var body = irt.Body.Instructions;
        var getLogic = (MethodReference)body.First(i => i.Operand is MethodReference r && r.Name == "get_Logic").Operand;
        var getCamMgr = (MethodReference)body.First(i => i.Operand is MethodReference r && r.Name == "get_CameraManager").Operand;
        var quads = body.Where(i => i.OpCode == OpCodes.Ldfld && i.Operand is FieldReference f && (f.Name == "gameQuadRenderer" || (all && f.Name == "uiQuadRenderer")))
                        .Select(i => (FieldReference)i.Operand).Distinct().ToList();
        if (quads.Count != (all ? 2 : 1)) throw new Exception($"expected the quads' fields, found {quads.Count}");
        var ret = body.Last(i => i.OpCode == OpCodes.Ret);
        var ip = irt.Body.GetILProcessor();
        foreach (var q in quads)
        {
            ip.InsertBefore(ret, ip.Create(OpCodes.Call, getLogic));
            ip.InsertBefore(ret, ip.Create(OpCodes.Callvirt, getCamMgr));
            ip.InsertBefore(ret, ip.Create(OpCodes.Ldfld, q));
            ip.InsertBefore(ret, ip.Create(OpCodes.Call, helper));
        }
        // 5. with "all": PopupAchievementWidget.Awake parks the pop-up at InitialPos, just above the 16:9 frame; moved
        //    up by the extra half height (+ a margin) so it is out of sight on the taller UI. It slides from there to
        //    EndPos and back as before.
        if (all)
        {
            var pw = m.GetType("Gameplay.UI.Others.MenuLogic.PopupAchievementWidget") ?? throw new Exception("no PopupAchievementWidget");
            var awake = pw.Methods.Single(x => x.Name == "Awake");
            var initPos = pw.Fields.Single(f => f.Name == "InitialPos");
            var getPos = MR("UnityEngine.Vector3 UnityEngine.Transform::get_localPosition()");
            var setPos = MR("System.Void UnityEngine.Transform::set_localPosition(UnityEngine.Vector3)");
            var vP = new VariableDefinition(getPos.ReturnType);
            awake.Body.Variables.Add(vP);
            var aip = awake.Body.GetILProcessor();
            var first = awake.Body.Instructions[0];
            foreach (var ins in new[] {
                aip.Create(OpCodes.Ldarg_0), aip.Create(OpCodes.Ldfld, initPos), aip.Create(OpCodes.Callvirt, getPos), aip.Create(OpCodes.Stloc, vP),
                aip.Create(OpCodes.Ldloca, vP), aip.Create(OpCodes.Ldloca, vP), aip.Create(OpCodes.Ldfld, fieldY),
                aip.Create(OpCodes.Ldc_R4, (h - 360) / 2f + 24f), aip.Create(OpCodes.Add), aip.Create(OpCodes.Stfld, fieldY),
                aip.Create(OpCodes.Ldarg_0), aip.Create(OpCodes.Ldfld, initPos), aip.Create(OpCodes.Ldloc, vP), aip.Create(OpCodes.Callvirt, setPos) })
                aip.InsertBefore(first, ins);
        }
        // the calls and fields the game itself already uses (generic instances included), by full name
        var used = new System.Collections.Generic.Dictionary<string, MemberReference>();
        foreach (var t in m.GetTypes())
            foreach (var me in t.Methods.Where(x => x.HasBody))
                foreach (var ins in me.Body.Instructions)
                    if (ins.Operand is MemberReference mr && (mr is MethodReference || mr is FieldReference) && !used.ContainsKey(mr.FullName))
                        used[mr.FullName] = mr;
        MethodReference U(string full) => used.TryGetValue(full, out var r) ? (MethodReference)r : Imp(full);
        MethodReference Imp(string full)   // a method the game does not call: imported from its type in the Managed folder
        {
            var tname = full.Substring(full.IndexOf(' ') + 1); tname = tname.Substring(0, tname.IndexOf("::"));
            var tref = m.GetTypeReferences().FirstOrDefault(t => t.FullName == tname) ?? throw new Exception("no type reference " + tname);
            var md = tref.Resolve()?.Methods.FirstOrDefault(x => x.FullName == full) ?? throw new Exception("not found: " + full);
            Console.WriteLine("blas43: imported " + full);
            return m.ImportReference(md);
        }
        FieldReference UF(string full) => used.TryGetValue(full, out var r) ? (FieldReference)r : throw new Exception("not used by the game: " + full);
        MethodReference G(string name, string arg, int nparams) =>   // Component::<name><arg>(...), a generic instance the game uses
            used.Values.OfType<GenericInstanceMethod>().FirstOrDefault(g => g.Name == name && g.DeclaringType.FullName == "UnityEngine.Component"
                && g.GenericArguments.Count == 1 && g.GenericArguments[0].FullName == arg && g.Parameters.Count == nparams)
            ?? Inst(name, arg, nparams);
        MethodReference Inst(string name, string arg, int nparams)   // the same generic method the game calls with another T
        {
            var any = used.Values.OfType<GenericInstanceMethod>().FirstOrDefault(g => g.Name == name && g.DeclaringType.FullName == "UnityEngine.Component"
                && g.GenericArguments.Count == 1 && g.Parameters.Count == nparams) ?? throw new Exception($"not used by the game: Component::{name}<T>");
            TypeReference tr = m.GetTypeReferences().FirstOrDefault(t => t.FullName == arg) ?? m.GetType(arg) ?? throw new Exception("no type " + arg);
            var gi = new GenericInstanceMethod(any.ElementMethod);
            gi.GenericArguments.Add(tr);
            return gi;
        }
        TypeReference GA(MethodReference g) => ((GenericInstanceMethod)g).GenericArguments[0];   // the T of a generic call
        var opImplicit = U("System.Boolean UnityEngine.Object::op_Implicit(UnityEngine.Object)");

        // 6. with "all": the menus fill the 4:3 screen. In the UI scene every menu is a 640x360 panel in the middle of
        //    the (now 640x480) canvas (sizeDelta 640x360); the ones whose background is a plain dark colour (inventory, map, options,
        //    save slots, dialogs, confirmations...) get that background h + 2|y| high (it covers the strips; children
        //    anchored to its edges, as the map's top and bottom bars, go to the screen's edges). Backgrounds that are
        //    pictures (teleport map, death screen, main menu) are left as they are. The map's view (Map, 270 high
        //    between those bars) grows by the extra height. Done at the start of UIController.Awake.
        if (all)
        {
            var rtRef = (TypeReference)U("UnityEngine.Vector2 UnityEngine.RectTransform::get_sizeDelta()").DeclaringType;
            var getSize = U("UnityEngine.Vector2 UnityEngine.RectTransform::get_sizeDelta()");
            var setSize = U("System.Void UnityEngine.RectTransform::set_sizeDelta(UnityEngine.Vector2)");
            var v2x = UF("System.Single UnityEngine.Vector2::x");
            var v2y = UF("System.Single UnityEngine.Vector2::y");
            var getRts = G("GetComponentsInChildren", "UnityEngine.RectTransform", 1);
            var getImage = G("GetComponent", "UnityEngine.UI.Image", 0);
            var getSprite = U("UnityEngine.Sprite UnityEngine.UI.Image::get_sprite()");
            var getColor = U("UnityEngine.Color UnityEngine.UI.Graphic::get_color()");
            var cr = UF("System.Single UnityEngine.Color::r"); var cg = UF("System.Single UnityEngine.Color::g"); var cb = UF("System.Single UnityEngine.Color::b");
            var find = U("UnityEngine.Transform UnityEngine.Transform::Find(System.String)");
            var getPos = U("UnityEngine.Vector2 UnityEngine.RectTransform::get_anchoredPosition()");
            var setPos2 = U("System.Void UnityEngine.RectTransform::set_anchoredPosition(UnityEngine.Vector2)");
            var absF = U("System.Single UnityEngine.Mathf::Abs(System.Single)");
            var v3ctor = U("System.Void UnityEngine.Vector3::.ctor(System.Single,System.Single,System.Single)");

            // UaMove(root, path, dy, dh): the RectTransform at root/path moved up by dy and made dh taller (none there: nothing)
            var mv = new MethodDefinition("UaMove", MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig, m.TypeSystem.Void);
            mv.Parameters.Add(new ParameterDefinition("root", ParameterAttributes.None, getTransform.ReturnType));
            mv.Parameters.Add(new ParameterDefinition("path", ParameterAttributes.None, m.TypeSystem.String));
            mv.Parameters.Add(new ParameterDefinition("dy", ParameterAttributes.None, m.TypeSystem.Single));
            mv.Parameters.Add(new ParameterDefinition("dh", ParameterAttributes.None, m.TypeSystem.Single));
            {
                var mrt = new VariableDefinition(rtRef); var mvv = new VariableDefinition(getSize.ReturnType);
                mv.Body.Variables.Add(mrt); mv.Body.Variables.Add(mvv);
                var q = mv.Body.GetILProcessor(); var qend = q.Create(OpCodes.Ret);
                q.Emit(OpCodes.Ldarg_0); q.Emit(OpCodes.Ldarg_1); q.Emit(OpCodes.Callvirt, find); q.Emit(OpCodes.Isinst, rtRef); q.Emit(OpCodes.Stloc, mrt);
                q.Emit(OpCodes.Ldloc, mrt); q.Emit(OpCodes.Call, opImplicit); q.Emit(OpCodes.Brfalse, qend);
                q.Emit(OpCodes.Ldloc, mrt); q.Emit(OpCodes.Callvirt, getPos); q.Emit(OpCodes.Stloc, mvv);
                q.Emit(OpCodes.Ldloca, mvv); q.Emit(OpCodes.Ldloca, mvv); q.Emit(OpCodes.Ldfld, v2y); q.Emit(OpCodes.Ldarg_2); q.Emit(OpCodes.Add); q.Emit(OpCodes.Stfld, v2y);
                q.Emit(OpCodes.Ldloc, mrt); q.Emit(OpCodes.Ldloc, mvv); q.Emit(OpCodes.Callvirt, setPos2);
                q.Emit(OpCodes.Ldloc, mrt); q.Emit(OpCodes.Callvirt, getSize); q.Emit(OpCodes.Stloc, mvv);
                q.Emit(OpCodes.Ldloca, mvv); q.Emit(OpCodes.Ldloca, mvv); q.Emit(OpCodes.Ldfld, v2y); q.Emit(OpCodes.Ldarg_3); q.Emit(OpCodes.Add); q.Emit(OpCodes.Stfld, v2y);
                q.Emit(OpCodes.Ldloc, mrt); q.Emit(OpCodes.Ldloc, mvv); q.Emit(OpCodes.Callvirt, setSize);
                q.Append(qend);
            }
            sm.Methods.Add(mv);
            // UaArt(root, path, k): a 640x360 picture anchored at its bottom-left corner scaled by k about the screen's
            // middle (it fills the height; the sides beyond the screen are cut)
            var ar = new MethodDefinition("UaArt", MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig, m.TypeSystem.Void);
            ar.Parameters.Add(new ParameterDefinition("root", ParameterAttributes.None, getTransform.ReturnType));
            ar.Parameters.Add(new ParameterDefinition("path", ParameterAttributes.None, m.TypeSystem.String));
            ar.Parameters.Add(new ParameterDefinition("k", ParameterAttributes.None, m.TypeSystem.Single));
            {
                var art = new VariableDefinition(rtRef); var av = new VariableDefinition(getSize.ReturnType);
                ar.Body.Variables.Add(art); ar.Body.Variables.Add(av);
                var q = ar.Body.GetILProcessor(); var qend = q.Create(OpCodes.Ret);
                q.Emit(OpCodes.Ldarg_0); q.Emit(OpCodes.Ldarg_1); q.Emit(OpCodes.Callvirt, find); q.Emit(OpCodes.Isinst, rtRef); q.Emit(OpCodes.Stloc, art);
                q.Emit(OpCodes.Ldloc, art); q.Emit(OpCodes.Call, opImplicit); q.Emit(OpCodes.Brfalse, qend);
                q.Emit(OpCodes.Ldloc, art); q.Emit(OpCodes.Ldarg_2); q.Emit(OpCodes.Ldarg_2); q.Emit(OpCodes.Ldc_R4, 1f); q.Emit(OpCodes.Newobj, v3ctor); q.Emit(OpCodes.Callvirt, setScale);
                q.Emit(OpCodes.Ldloc, art); q.Emit(OpCodes.Callvirt, getPos); q.Emit(OpCodes.Stloc, av);
                q.Emit(OpCodes.Ldloca, av); q.Emit(OpCodes.Ldc_R4, -320f); q.Emit(OpCodes.Ldarg_2); q.Emit(OpCodes.Ldc_R4, 1f); q.Emit(OpCodes.Sub); q.Emit(OpCodes.Mul); q.Emit(OpCodes.Stfld, v2x);
                q.Emit(OpCodes.Ldloca, av); q.Emit(OpCodes.Ldc_R4, -180f); q.Emit(OpCodes.Ldarg_2); q.Emit(OpCodes.Ldc_R4, 1f); q.Emit(OpCodes.Sub); q.Emit(OpCodes.Mul); q.Emit(OpCodes.Stfld, v2y);
                q.Emit(OpCodes.Ldloc, art); q.Emit(OpCodes.Ldloc, av); q.Emit(OpCodes.Callvirt, setPos2);
                q.Append(qend);
            }
            sm.Methods.Add(ar);

            var mh = new MethodDefinition("UaMenus43", MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig, m.TypeSystem.Void);
            mh.Parameters.Add(new ParameterDefinition("root", ParameterAttributes.None, getTransform.ReturnType));
            var lArr = new VariableDefinition(new ArrayType(rtRef)); var lI = new VariableDefinition(m.TypeSystem.Int32);
            var lRt = new VariableDefinition(rtRef); var lS = new VariableDefinition(getSize.ReturnType); 
            var lIm = new VariableDefinition(GA(getImage)); var lC = new VariableDefinition(getColor.ReturnType); var lP = new VariableDefinition(getSize.ReturnType);
            foreach (var v in new[] { lArr, lI, lRt, lS, lIm, lC, lP }) mh.Body.Variables.Add(v);
            var p = mh.Body.GetILProcessor();
            var next = p.Create(OpCodes.Ldloc, lI); var cond = p.Create(OpCodes.Ldloc, lI); var loop = p.Create(OpCodes.Ldloc, lArr);
            var mapPart = p.Create(OpCodes.Ldarg_0); var end = p.Create(OpCodes.Ret);
            void Cmp(VariableDefinition v, FieldReference f, float k, OpCode skip) { p.Emit(OpCodes.Ldloca, v); p.Emit(OpCodes.Ldfld, f); p.Emit(OpCodes.Ldc_R4, k); p.Emit(skip, next); }
            p.Emit(OpCodes.Ldarg_0); p.Emit(OpCodes.Ldc_I4_1); p.Emit(OpCodes.Callvirt, getRts); p.Emit(OpCodes.Stloc, lArr);
            p.Emit(OpCodes.Ldc_I4_0); p.Emit(OpCodes.Stloc, lI); p.Emit(OpCodes.Br, cond);
            p.Append(loop); p.Emit(OpCodes.Ldloc, lI); p.Emit(OpCodes.Ldelem_Ref); p.Emit(OpCodes.Stloc, lRt);
            p.Emit(OpCodes.Ldloc, lRt); p.Emit(OpCodes.Callvirt, getSize); p.Emit(OpCodes.Stloc, lS);
            Cmp(lS, v2x, 639.5f, OpCodes.Ble_Un); Cmp(lS, v2x, 640.5f, OpCodes.Bge_Un);       // 640 wide
            Cmp(lS, v2y, 359.5f, OpCodes.Ble_Un); Cmp(lS, v2y, 360.5f, OpCodes.Bge_Un);       // 360 high
            p.Emit(OpCodes.Ldloc, lRt); p.Emit(OpCodes.Callvirt, getImage); p.Emit(OpCodes.Stloc, lIm);
            p.Emit(OpCodes.Ldloc, lIm); p.Emit(OpCodes.Call, opImplicit); p.Emit(OpCodes.Brfalse, next);             // an Image
            p.Emit(OpCodes.Ldloc, lIm); p.Emit(OpCodes.Callvirt, getSprite); p.Emit(OpCodes.Call, opImplicit); p.Emit(OpCodes.Brtrue, next);   // no picture
            p.Emit(OpCodes.Ldloc, lIm); p.Emit(OpCodes.Callvirt, getColor); p.Emit(OpCodes.Stloc, lC);
            Cmp(lC, cr, 0.2f, OpCodes.Bgt_Un); Cmp(lC, cg, 0.2f, OpCodes.Bgt_Un); Cmp(lC, cb, 0.2f, OpCodes.Bgt_Un);   // dark
            // height h + 2|y| (a panel a few lines off the middle still covers the screen; the map's bars at its edges)
            p.Emit(OpCodes.Ldloc, lRt); p.Emit(OpCodes.Callvirt, getPos); p.Emit(OpCodes.Stloc, lP);
            p.Emit(OpCodes.Ldloca, lS); p.Emit(OpCodes.Ldloca, lP); p.Emit(OpCodes.Ldfld, v2y); p.Emit(OpCodes.Call, absF);
            p.Emit(OpCodes.Ldc_R4, 2f); p.Emit(OpCodes.Mul); p.Emit(OpCodes.Ldc_R4, (float)h); p.Emit(OpCodes.Add); p.Emit(OpCodes.Stfld, v2y);
            p.Emit(OpCodes.Ldloc, lRt); p.Emit(OpCodes.Ldloc, lS); p.Emit(OpCodes.Callvirt, setSize);
            p.Append(next); p.Emit(OpCodes.Ldc_I4_1); p.Emit(OpCodes.Add); p.Emit(OpCodes.Stloc, lI);
            p.Append(cond); p.Emit(OpCodes.Ldloc, lArr); p.Emit(OpCodes.Ldlen); p.Emit(OpCodes.Conv_I4); p.Emit(OpCodes.Blt, loop);
            // then the moves: the map's view taller; the inventory's frame (its panel, the header with the tabs and the
            // top border, the bottom border, the Exit prompt and the help lines) spread to the 4:3 screen's height
            float ex = h - 360f, half = ex / 2f;
            const string inv = "Content/UI_NEWINVENTORY/External/Background";
            var moves = new (string path, float dy, float dh)[] {
                ("Content/UI_PAUSE/UI_NEWMAP/Background/Map", 0, ex),
                (inv, 0, ex),
                (inv + "/Headers", half, 0),
                (inv + "/Headers/Inventory/LowerBorder", -ex, 0),
                (inv + "/Headers/Inventory/ButtonClose", -ex, 0),
                (inv + "/Headers/SkillsUnlock", -half, 0),
                (inv + "/Layout_Normal/Help_Text", -half, 0),
                (inv + "/Layout_Normal/Help_Text_NotUnequipable", -half, 0),
                (inv + "/Layout_Skills/Help_Text", -half, 0),
                (inv + "/Layout_Skills/Buttons", -half, 0),
            };
            p.Append(mapPart); p.Emit(OpCodes.Pop);   // (mapPart is the first instruction after the loop: ldarg.0, popped)
            foreach (var (path, dy, dhh) in moves)
            { p.Emit(OpCodes.Ldarg_0); p.Emit(OpCodes.Ldstr, path); p.Emit(OpCodes.Ldc_R4, dy); p.Emit(OpCodes.Ldc_R4, dhh); p.Emit(OpCodes.Call, mv); }
            // the main menu's pictures (the still one and the animated one with its details) fill the height
            foreach (var path in new[] { "Content/UI_MAINMENU/Menu/StaticBackground", "Content/UI_MAINMENU/Menu/AnimatedBackgroundRoot" })
            { p.Emit(OpCodes.Ldarg_0); p.Emit(OpCodes.Ldstr, path); p.Emit(OpCodes.Ldc_R4, h / 360f); p.Emit(OpCodes.Call, ar); }
            // the Prie Dieu's teleport map (TeleportWidget: a 640x360 picture with the destinations placed on it, the "Back"
            // and place name at its edges) keeps its size, with a black backing behind it over the whole screen: the
            // game's world no longer shows above and below it
            // the options screens (OptionsWidget: the pause menu's and the main menu's) sat 32 px right of the middle (the
            // statue 63 px from the left edge, the frame running past the right one): each moved 32 px left, and its plain
            // dark 640-wide backgrounds made 64 px wider, so they still cover the whole screen
            var owType = m.GetType("Gameplay.UI.Others.MenuLogic.OptionsWidget");
            if (owType != null)
            {
                var findOws = G("GetComponentsInChildren", owType.FullName, 1);
                var sh = new MethodDefinition("UaCentreOptions", MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig, m.TypeSystem.Void);
                sh.Parameters.Add(new ParameterDefinition("root", ParameterAttributes.None, getTransform.ReturnType));
                var sW = new VariableDefinition(new ArrayType(owType)); var sI = new VariableDefinition(m.TypeSystem.Int32); var sR = new VariableDefinition(rtRef);
                var sP = new VariableDefinition(getSize.ReturnType); var sA = new VariableDefinition(new ArrayType(rtRef)); var sJ = new VariableDefinition(m.TypeSystem.Int32);
                var sIm = new VariableDefinition(GA(getImage));
                foreach (var v in new[] { sW, sI, sR, sP, sA, sJ, sIm }) sh.Body.Variables.Add(v);
                var c = sh.Body.GetILProcessor();
                var oNext = c.Create(OpCodes.Ldloc, sI); var oCond = c.Create(OpCodes.Ldloc, sI); var oLoop = c.Create(OpCodes.Ldloc, sW);
                var iNext = c.Create(OpCodes.Ldloc, sJ); var iCond = c.Create(OpCodes.Ldloc, sJ); var iLoop = c.Create(OpCodes.Ldloc, sA);
                c.Emit(OpCodes.Ldarg_0); c.Emit(OpCodes.Ldc_I4_1); c.Emit(OpCodes.Callvirt, findOws); c.Emit(OpCodes.Stloc, sW);
                c.Emit(OpCodes.Ldc_I4_0); c.Emit(OpCodes.Stloc, sI); c.Emit(OpCodes.Br, oCond);
                c.Append(oLoop); c.Emit(OpCodes.Ldloc, sI); c.Emit(OpCodes.Ldelem_Ref); c.Emit(OpCodes.Callvirt, getTransform); c.Emit(OpCodes.Isinst, rtRef); c.Emit(OpCodes.Stloc, sR);
                c.Emit(OpCodes.Ldloc, sR); c.Emit(OpCodes.Call, opImplicit); c.Emit(OpCodes.Brfalse, oNext);
                c.Emit(OpCodes.Ldloc, sR); c.Emit(OpCodes.Callvirt, getPos); c.Emit(OpCodes.Stloc, sP);
                c.Emit(OpCodes.Ldloca, sP); c.Emit(OpCodes.Ldloca, sP); c.Emit(OpCodes.Ldfld, v2x); c.Emit(OpCodes.Ldc_R4, -32f); c.Emit(OpCodes.Add); c.Emit(OpCodes.Stfld, v2x);
                c.Emit(OpCodes.Ldloc, sR); c.Emit(OpCodes.Ldloc, sP); c.Emit(OpCodes.Callvirt, setPos2);
                c.Emit(OpCodes.Ldloc, sR); c.Emit(OpCodes.Ldc_I4_1); c.Emit(OpCodes.Callvirt, getRts); c.Emit(OpCodes.Stloc, sA);
                c.Emit(OpCodes.Ldc_I4_0); c.Emit(OpCodes.Stloc, sJ); c.Emit(OpCodes.Br, iCond);
                c.Append(iLoop); c.Emit(OpCodes.Ldloc, sJ); c.Emit(OpCodes.Ldelem_Ref); c.Emit(OpCodes.Stloc, sR);
                c.Emit(OpCodes.Ldloc, sR); c.Emit(OpCodes.Callvirt, getSize); c.Emit(OpCodes.Stloc, sP);
                c.Emit(OpCodes.Ldloca, sP); c.Emit(OpCodes.Ldfld, v2x); c.Emit(OpCodes.Ldc_R4, 639.5f); c.Emit(OpCodes.Ble_Un, iNext);
                c.Emit(OpCodes.Ldloca, sP); c.Emit(OpCodes.Ldfld, v2x); c.Emit(OpCodes.Ldc_R4, 640.5f); c.Emit(OpCodes.Bge_Un, iNext);
                c.Emit(OpCodes.Ldloc, sR); c.Emit(OpCodes.Callvirt, getImage); c.Emit(OpCodes.Stloc, sIm);
                c.Emit(OpCodes.Ldloc, sIm); c.Emit(OpCodes.Call, opImplicit); c.Emit(OpCodes.Brfalse, iNext);
                c.Emit(OpCodes.Ldloc, sIm); c.Emit(OpCodes.Callvirt, getSprite); c.Emit(OpCodes.Call, opImplicit); c.Emit(OpCodes.Brtrue, iNext);
                c.Emit(OpCodes.Ldloca, sP); c.Emit(OpCodes.Ldloca, sP); c.Emit(OpCodes.Ldfld, v2x); c.Emit(OpCodes.Ldc_R4, 64f); c.Emit(OpCodes.Add); c.Emit(OpCodes.Stfld, v2x);
                c.Emit(OpCodes.Ldloc, sR); c.Emit(OpCodes.Ldloc, sP); c.Emit(OpCodes.Callvirt, setSize);
                c.Append(iNext); c.Emit(OpCodes.Ldc_I4_1); c.Emit(OpCodes.Add); c.Emit(OpCodes.Stloc, sJ);
                c.Append(iCond); c.Emit(OpCodes.Ldloc, sA); c.Emit(OpCodes.Ldlen); c.Emit(OpCodes.Conv_I4); c.Emit(OpCodes.Blt, iLoop);
                c.Append(oNext); c.Emit(OpCodes.Ldc_I4_1); c.Emit(OpCodes.Add); c.Emit(OpCodes.Stloc, sI);
                c.Append(oCond); c.Emit(OpCodes.Ldloc, sW); c.Emit(OpCodes.Ldlen); c.Emit(OpCodes.Conv_I4); c.Emit(OpCodes.Blt, oLoop);
                c.Emit(OpCodes.Ret);
                sm.Methods.Add(sh);
                p.Emit(OpCodes.Ldarg_0); p.Emit(OpCodes.Call, sh);
            }
            var twType = m.GetType("TeleportWidget");
            if (twType != null)
            {
                var goType = (TypeReference)U("UnityEngine.GameObject UnityEngine.Component::get_gameObject()").ReturnType;
                var typeFromHandle = U("System.Type System.Type::GetTypeFromHandle(System.RuntimeTypeHandle)");
                var goCtor = U("System.Void UnityEngine.GameObject::.ctor(System.String,System.Type[])");
                var goTr = U("UnityEngine.Transform UnityEngine.GameObject::get_transform()");
                var setParent = U("System.Void UnityEngine.Transform::SetParent(UnityEngine.Transform,System.Boolean)");
                var firstSib = U("System.Void UnityEngine.Transform::SetAsFirstSibling()");
                var v2ctor = U("System.Void UnityEngine.Vector2::.ctor(System.Single,System.Single)");
                var black = U("UnityEngine.Color UnityEngine.Color::get_black()");
                var setColor = U("System.Void UnityEngine.UI.Graphic::set_color(UnityEngine.Color)");
                var setRaycast = U("System.Void UnityEngine.UI.Graphic::set_raycastTarget(System.Boolean)");
                var imgType = GA(getImage);
                var bb = new MethodDefinition("UaBlackBehind", MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig, m.TypeSystem.Void);
                bb.Parameters.Add(new ParameterDefinition("t", ParameterAttributes.None, getTransform.ReturnType));
                var bG = new VariableDefinition(goType); var bR = new VariableDefinition(rtRef); var bI = new VariableDefinition(imgType);
                foreach (var v in new[] { bG, bR, bI }) bb.Body.Variables.Add(v);
                var b = bb.Body.GetILProcessor();
                var typeType = typeFromHandle.ReturnType;          // (the game's own System.Type)
                b.Emit(OpCodes.Ldstr, "UaBlack"); b.Emit(OpCodes.Ldc_I4_2); b.Emit(OpCodes.Newarr, typeType);
                b.Emit(OpCodes.Dup); b.Emit(OpCodes.Ldc_I4_0); b.Emit(OpCodes.Ldtoken, rtRef); b.Emit(OpCodes.Call, typeFromHandle); b.Emit(OpCodes.Stelem_Ref);
                b.Emit(OpCodes.Dup); b.Emit(OpCodes.Ldc_I4_1); b.Emit(OpCodes.Ldtoken, imgType); b.Emit(OpCodes.Call, typeFromHandle); b.Emit(OpCodes.Stelem_Ref);
                b.Emit(OpCodes.Newobj, goCtor); b.Emit(OpCodes.Stloc, bG);
                b.Emit(OpCodes.Ldloc, bG); b.Emit(OpCodes.Callvirt, goTr); b.Emit(OpCodes.Isinst, rtRef); b.Emit(OpCodes.Stloc, bR);
                b.Emit(OpCodes.Ldloc, bR); b.Emit(OpCodes.Ldarg_0); b.Emit(OpCodes.Ldc_I4_0); b.Emit(OpCodes.Callvirt, setParent);
                b.Emit(OpCodes.Ldloc, bR); b.Emit(OpCodes.Callvirt, firstSib);
                b.Emit(OpCodes.Ldloc, bR); b.Emit(OpCodes.Ldc_R4, 2000f); b.Emit(OpCodes.Ldc_R4, 2000f); b.Emit(OpCodes.Newobj, v2ctor); b.Emit(OpCodes.Callvirt, setSize);
                b.Emit(OpCodes.Ldloc, bR); b.Emit(OpCodes.Callvirt, getImage); b.Emit(OpCodes.Stloc, bI);
                b.Emit(OpCodes.Ldloc, bI); b.Emit(OpCodes.Call, black); b.Emit(OpCodes.Callvirt, setColor);
                b.Emit(OpCodes.Ldloc, bI); b.Emit(OpCodes.Ldc_I4_0); b.Emit(OpCodes.Callvirt, setRaycast);
                b.Emit(OpCodes.Ret);
                sm.Methods.Add(bb);
                var findTw = G("GetComponentInChildren", "TeleportWidget", 1);
                var lTw = new VariableDefinition(twType); mh.Body.Variables.Add(lTw);
                p.Emit(OpCodes.Ldarg_0); p.Emit(OpCodes.Ldc_I4_1); p.Emit(OpCodes.Callvirt, findTw); p.Emit(OpCodes.Stloc, lTw);
                p.Emit(OpCodes.Ldloc, lTw); p.Emit(OpCodes.Call, opImplicit); p.Emit(OpCodes.Brfalse, end);
                p.Emit(OpCodes.Ldloc, lTw); p.Emit(OpCodes.Callvirt, getTransform); p.Emit(OpCodes.Call, bb);
            }
            p.Append(end);
            sm.Methods.Add(mh);

            var uic = m.GetType("Gameplay.UI.UIController") ?? throw new Exception("no UIController");
            var awakeU = uic.Methods.Single(x => x.Name == "Awake");
            var uip = awakeU.Body.GetILProcessor(); var f0 = awakeU.Body.Instructions[0];
            uip.InsertBefore(f0, uip.Create(OpCodes.Ldarg_0));
            uip.InsertBefore(f0, uip.Create(OpCodes.Call, getTransform));
            uip.InsertBefore(f0, uip.Create(OpCodes.Call, mh));
        }

        // 7. unless "nofps": the Video options' VSync entry becomes "FPS Counter" (ua_host's UA_FPS_OSD_TOGGLE=vsync
        //    shows its frame-rate counter while Unity's vSyncCount > 0; Unity's call still goes through). The label is
        //    set in OptionsWidget.Initialize (its I2 Localize component removed, so a language change keeps it), and
        //    the saved choice is applied at the start of ApplyVideoOptionsFromFile (which returns early when the
        //    saved resolution is not one of the screen's).
        bool fps = !a.Skip(2).Contains("nofps");
        if (fps)
        {
            var ow = m.GetType("Gameplay.UI.Others.MenuLogic.OptionsWidget") ?? throw new Exception("no OptionsWidget");
            var vsyncButton = ow.Fields.Single(f => f.Name == "vsyncButton");
            var currentVsync = ow.Fields.Single(f => f.Name == "currentVsync");
            var setVsync = U("System.Void UnityEngine.QualitySettings::set_vSyncCount(System.Int32)");
            var getLoc = G("GetComponent", "I2.Loc.Localize", 0);
            var getText = G("GetComponent", "UnityEngine.UI.Text", 0);
            var setText = U("System.Void UnityEngine.UI.Text::set_text(System.String)");
            var destroyNow = U("System.Void UnityEngine.Object::DestroyImmediate(UnityEngine.Object)");

            var init = ow.Methods.Single(x => x.Name == "Initialize");
            var lEb = new VariableDefinition(vsyncButton.FieldType); var lLo = new VariableDefinition(GA(getLoc)); var lTx = new VariableDefinition(GA(getText));
            foreach (var v in new[] { lEb, lLo, lTx }) init.Body.Variables.Add(v);
            var ip2 = init.Body.GetILProcessor();
            var iret = init.Body.Instructions.Last();
            if (iret.OpCode != OpCodes.Ret || init.Body.Instructions.Count(i => i.OpCode == OpCodes.Ret) != 1) throw new Exception("Initialize: expected one ret at the end");
            var l2 = ip2.Create(OpCodes.Ldloc, lEb);
            foreach (var ins in new[] {
                ip2.Create(OpCodes.Ldarg_0), ip2.Create(OpCodes.Ldfld, vsyncButton), ip2.Create(OpCodes.Stloc, lEb),
                ip2.Create(OpCodes.Ldloc, lEb), ip2.Create(OpCodes.Call, opImplicit), ip2.Create(OpCodes.Brfalse, iret),
                ip2.Create(OpCodes.Ldloc, lEb), ip2.Create(OpCodes.Callvirt, getLoc), ip2.Create(OpCodes.Stloc, lLo),
                ip2.Create(OpCodes.Ldloc, lLo), ip2.Create(OpCodes.Call, opImplicit), ip2.Create(OpCodes.Brfalse, l2),
                ip2.Create(OpCodes.Ldloc, lLo), ip2.Create(OpCodes.Call, destroyNow),
                l2, ip2.Create(OpCodes.Callvirt, getText), ip2.Create(OpCodes.Stloc, lTx),
                ip2.Create(OpCodes.Ldloc, lTx), ip2.Create(OpCodes.Call, opImplicit), ip2.Create(OpCodes.Brfalse, iret),
                ip2.Create(OpCodes.Ldloc, lTx), ip2.Create(OpCodes.Ldstr, "FPS Counter"), ip2.Create(OpCodes.Callvirt, setText) })
                ip2.InsertBefore(iret, ins);

            var apply = ow.Methods.Single(x => x.Name == "ApplyVideoOptionsFromFile");
            var ap = apply.Body.GetILProcessor(); var a0 = apply.Body.Instructions[0];
            var one = ap.Create(OpCodes.Ldc_I4_1); var set = ap.Create(OpCodes.Call, setVsync);
            foreach (var ins in new[] { ap.Create(OpCodes.Ldarg_0), ap.Create(OpCodes.Ldfld, currentVsync), ap.Create(OpCodes.Brtrue, one),
                                        ap.Create(OpCodes.Ldc_I4_0), ap.Create(OpCodes.Br, set), one, set })
                ap.InsertBefore(a0, ins);
        }
        // 9. unless "nocheats": a "Cheats" row in the pause menu's options list, below Tutorial (above Exit to Main Menu),
        //    a copy of the Tutorial row (its own button, its label set in code), shown only in a game (not in the main
        //    menu's options, where there is nothing to cheat on). Choosing it sets OptionsWidget.UaCheatsRequested, which
        //    the port's host (ua_host UA_CHEATS, "request") reads: it opens its cheats menu over the game and sets it back.
        //    Done at every end of UpdateMenuButtons (made once, then shown or hidden and linked into the d-pad order).
        bool cheats = !a.Skip(2).Contains("nocheats");
        if (cheats)
        {
            var ow = m.GetType("Gameplay.UI.Others.MenuLogic.OptionsWidget") ?? throw new Exception("no OptionsWidget");
            var ebType = m.GetType("Gameplay.UI.Others.Buttons.EventsButton") ?? throw new Exception("no EventsButton");
            var clickType = ebType.NestedTypes.Single(t => t.Name == "ButtonClickedEvent");
            FieldDefinition F(string n) => ow.Fields.Single(f => f.Name == n);
            var tut = F("TutorialMenuOption"); var before = F("beforeToTutorialMenuOption"); var exitOpt = F("ExitToMainMenuOption");
            var initial = F("initialOptions");
            var link = ow.Methods.Single(x => x.Name == "LinkButtonsVertical");
            var upd = ow.Methods.Single(x => x.Name == "UpdateMenuButtons");
            var getGo = U("UnityEngine.GameObject UnityEngine.Component::get_gameObject()");
            var getParent = U("UnityEngine.Transform UnityEngine.Transform::get_parent()");
            var goTransform = U("UnityEngine.Transform UnityEngine.GameObject::get_transform()");
            var setActive = U("System.Void UnityEngine.GameObject::SetActive(System.Boolean)");
            var activeSelf = U("System.Boolean UnityEngine.GameObject::get_activeSelf()");
            var inst = U("UnityEngine.Object UnityEngine.Object::Instantiate(UnityEngine.Object,UnityEngine.Transform)");
            var getSib = U("System.Int32 UnityEngine.Transform::GetSiblingIndex()");
            var setSib = U("System.Void UnityEngine.Transform::SetSiblingIndex(System.Int32)");
            var findEb = G("GetComponentInChildren", ebType.FullName, 1);
            var findLoc = G("GetComponentInChildren", "I2.Loc.Localize", 1);
            var findText = G("GetComponentInChildren", "UnityEngine.UI.Text", 1);
            var setText = U("System.Void UnityEngine.UI.Text::set_text(System.String)");
            var destroyNow = U("System.Void UnityEngine.Object::DestroyImmediate(UnityEngine.Object)");
            var addListener = U("System.Void UnityEngine.Events.UnityEvent::AddListener(UnityEngine.Events.UnityAction)");
            var actionCtor = U("System.Void UnityEngine.Events.UnityAction::.ctor(System.Object,System.IntPtr)");
            var setOnClick = ebType.Methods.Single(x => x.Name == "set_onClick");
            var getOnClick = ebType.Methods.Single(x => x.Name == "get_onClick");
            var clickCtor = clickType.Methods.Single(x => x.IsConstructor && !x.IsStatic && x.Parameters.Count == 0);
            var goType = (TypeReference)getGo.ReturnType;
            var setEnabled = U("System.Void UnityEngine.Behaviour::set_enabled(System.Boolean)");

            var requested = new FieldDefinition("UaCheatsRequested", FieldAttributes.Public | FieldAttributes.Static, m.TypeSystem.Boolean);
            ow.Fields.Add(requested);
            var cheatsBtn = new FieldDefinition("uaCheats", FieldAttributes.Private, ebType);
            ow.Fields.Add(cheatsBtn);

            // static void UaCheatsRequest() { UaCheatsRequested = true; }
            var req = new MethodDefinition("UaCheatsRequest", MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig, m.TypeSystem.Void);
            { var q = req.Body.GetILProcessor(); q.Emit(OpCodes.Ldc_I4_1); q.Emit(OpCodes.Stsfld, requested); q.Emit(OpCodes.Ret); }
            ow.Methods.Add(req);

            // static void UaCheatsSelected() { UaCheatsWidget.Option_OnSelect(UaCheatsRowGo); }: the row's own "selected"
            // (the copy of the Tips row kept the Tips row's, which put the cursor back on Gameplay Tips at once)
            var wField = new FieldDefinition("UaCheatsWidget", FieldAttributes.Private | FieldAttributes.Static, ow);
            var rowField = new FieldDefinition("UaCheatsRowGo", FieldAttributes.Private | FieldAttributes.Static, goType);
            ow.Fields.Add(wField); ow.Fields.Add(rowField);
            var onSel = ow.Methods.Single(x => x.Name == "Option_OnSelect");
            var selm = new MethodDefinition("UaCheatsSelected", MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig, m.TypeSystem.Void);
            { var q = selm.Body.GetILProcessor(); var qr = q.Create(OpCodes.Ret);
              q.Emit(OpCodes.Ldsfld, wField); q.Emit(OpCodes.Call, opImplicit); q.Emit(OpCodes.Brfalse, qr);
              q.Emit(OpCodes.Ldsfld, wField); q.Emit(OpCodes.Ldsfld, rowField); q.Emit(OpCodes.Callvirt, onSel); q.Append(qr); }
            ow.Methods.Add(selm);
            var selType = ebType.NestedTypes.Single(t => t.Name == "ButtonSelectedEvent");
            var selCtor = selType.Methods.Single(x => x.IsConstructor && !x.IsStatic && x.Parameters.Count == 0);
            var setOnSel = ebType.Methods.Single(x => x.Name == "set_onSelected");
            var getOnSel = ebType.Methods.Single(x => x.Name == "get_onSelected");

            // void UaCheatsRow(): the row made once (a copy of the Tutorial row), then shown in a game and linked
            var row = new MethodDefinition("UaCheatsRow", MethodAttributes.Private | MethodAttributes.HideBySig, m.TypeSystem.Void);
            var vSrc = new VariableDefinition(goType); var vRow = new VariableDefinition(goType); var vEb = new VariableDefinition(ebType);
            var vLo = new VariableDefinition(GA(findLoc)); var vTx = new VariableDefinition(GA(findText)); var vPrev = new VariableDefinition(ebType);
            foreach (var v in new[] { vSrc, vRow, vEb, vLo, vTx, vPrev }) row.Body.Variables.Add(v);
            var r = row.Body.GetILProcessor();
            var rret = r.Create(OpCodes.Ret); var made = r.Create(OpCodes.Ldarg_0); var noLoc = r.Create(OpCodes.Ldloc, vRow);
            var setName = r.Create(OpCodes.Ldloc, vEb); var show = r.Create(OpCodes.Ldarg_0); var usePrev = r.Create(OpCodes.Stloc, vPrev);
            var tutOn = r.Create(OpCodes.Ldarg_0);
            // if (!tut) return; if (uaCheats) goto made;
            r.Emit(OpCodes.Ldarg_0); r.Emit(OpCodes.Ldfld, tut); r.Emit(OpCodes.Call, opImplicit); r.Emit(OpCodes.Brfalse, rret);
            r.Emit(OpCodes.Ldarg_0); r.Emit(OpCodes.Ldfld, cheatsBtn); r.Emit(OpCodes.Call, opImplicit); r.Emit(OpCodes.Brtrue, made);
            // src = tut.transform.parent.gameObject; row = (GameObject)Instantiate(src, src.transform.parent)
            r.Emit(OpCodes.Ldarg_0); r.Emit(OpCodes.Ldfld, tut); r.Emit(OpCodes.Callvirt, getTransform); r.Emit(OpCodes.Callvirt, getParent); r.Emit(OpCodes.Callvirt, getGo); r.Emit(OpCodes.Stloc, vSrc);
            r.Emit(OpCodes.Ldloc, vSrc); r.Emit(OpCodes.Ldloc, vSrc); r.Emit(OpCodes.Callvirt, goTransform); r.Emit(OpCodes.Callvirt, getParent);
            r.Emit(OpCodes.Call, inst); r.Emit(OpCodes.Castclass, goType); r.Emit(OpCodes.Stloc, vRow);
            // row.transform.SetSiblingIndex(src.transform.GetSiblingIndex() + 1)
            r.Emit(OpCodes.Ldloc, vRow); r.Emit(OpCodes.Callvirt, goTransform);
            r.Emit(OpCodes.Ldloc, vSrc); r.Emit(OpCodes.Callvirt, goTransform); r.Emit(OpCodes.Callvirt, getSib); r.Emit(OpCodes.Ldc_I4_1); r.Emit(OpCodes.Add);
            r.Emit(OpCodes.Callvirt, setSib);
            // eb = row.transform.GetComponentInChildren<EventsButton>(true); eb.onClick = new ButtonClickedEvent(); eb.onClick.AddListener(UaCheatsRequest)
            r.Emit(OpCodes.Ldloc, vRow); r.Emit(OpCodes.Callvirt, goTransform); r.Emit(OpCodes.Ldc_I4_1); r.Emit(OpCodes.Callvirt, findEb); r.Emit(OpCodes.Stloc, vEb);
            r.Emit(OpCodes.Ldloc, vEb); r.Emit(OpCodes.Newobj, clickCtor); r.Emit(OpCodes.Callvirt, setOnClick);
            r.Emit(OpCodes.Ldloc, vEb); r.Emit(OpCodes.Callvirt, getOnClick); r.Emit(OpCodes.Ldnull); r.Emit(OpCodes.Ldftn, req); r.Emit(OpCodes.Newobj, actionCtor);
            r.Emit(OpCodes.Callvirt, addListener);
            r.Emit(OpCodes.Ldloc, vEb); r.Emit(OpCodes.Newobj, selCtor); r.Emit(OpCodes.Callvirt, setOnSel);
            r.Emit(OpCodes.Ldloc, vEb); r.Emit(OpCodes.Callvirt, getOnSel); r.Emit(OpCodes.Ldnull); r.Emit(OpCodes.Ldftn, selm); r.Emit(OpCodes.Newobj, actionCtor);
            r.Emit(OpCodes.Callvirt, addListener);
            // the row's MenuButton (colours, sounds) keeps its own OnSelectAction from the Tips row: emptied (selecting the
            // copy ran the Tips row's actions, which put the cursor straight back on Gameplay Tips)
            var mbType = m.GetType("Gameplay.UI.Others.Buttons.MenuButton") ?? throw new Exception("no MenuButton");
            var mbAction = mbType.Fields.Single(f => f.Name == "OnSelectAction");
            var findMb = G("GetComponentInChildren", mbType.FullName, 1);
            var ueCtor = U("System.Void UnityEngine.Events.UnityEvent::.ctor()");
            var vMb = new VariableDefinition(mbType); row.Body.Variables.Add(vMb);
            var noMb = r.Create(OpCodes.Nop);
            r.Emit(OpCodes.Ldloc, vRow); r.Emit(OpCodes.Callvirt, goTransform); r.Emit(OpCodes.Ldc_I4_1); r.Emit(OpCodes.Callvirt, findMb); r.Emit(OpCodes.Stloc, vMb);
            r.Emit(OpCodes.Ldloc, vMb); r.Emit(OpCodes.Call, opImplicit); r.Emit(OpCodes.Brfalse, noMb);
            r.Emit(OpCodes.Ldloc, vMb); r.Emit(OpCodes.Newobj, ueCtor); r.Emit(OpCodes.Stfld, mbAction);
            r.Append(noMb);
            // its label: the I2 Localize component removed, the text "Cheats"
            r.Emit(OpCodes.Ldloc, vRow); r.Emit(OpCodes.Callvirt, goTransform); r.Emit(OpCodes.Ldc_I4_1); r.Emit(OpCodes.Callvirt, findLoc); r.Emit(OpCodes.Stloc, vLo);
            r.Emit(OpCodes.Ldloc, vLo); r.Emit(OpCodes.Call, opImplicit); r.Emit(OpCodes.Brfalse, noLoc);
            r.Emit(OpCodes.Ldloc, vLo); r.Emit(OpCodes.Call, destroyNow);
            r.Append(noLoc); r.Emit(OpCodes.Callvirt, goTransform); r.Emit(OpCodes.Ldc_I4_1); r.Emit(OpCodes.Callvirt, findText); r.Emit(OpCodes.Stloc, vTx);
            r.Emit(OpCodes.Ldloc, vTx); r.Emit(OpCodes.Call, opImplicit); r.Emit(OpCodes.Brfalse, setName);
            r.Emit(OpCodes.Ldloc, vTx); r.Emit(OpCodes.Ldstr, "Cheats"); r.Emit(OpCodes.Callvirt, setText);
            r.Append(setName); r.Emit(OpCodes.Stloc, vEb);                       // (a no-op pair: the branch target)
            // the game's KeepFocus (on the menus' roots) puts the cursor back on the last allowed row whenever it lands on
            // one not in its list: every list that allows the Tips row gets the copy's text too (its field made public)
            var kfType = m.GetType("Gameplay.UI.Others.KeepFocus") ?? throw new Exception("no KeepFocus");
            var kfList = kfType.Fields.Single(f => f.Name == "allowedObjects");
            kfList.Attributes = (kfList.Attributes & ~FieldAttributes.FieldAccessMask) | FieldAttributes.Public;
            var findKfs = G("GetComponentsInChildren", kfType.FullName, 1);
            var getRoot = U("UnityEngine.Transform UnityEngine.Transform::get_root()");
            var lContains = U("System.Boolean System.Collections.Generic.List`1<UnityEngine.GameObject>::Contains(!0)");
            var lAdd = U("System.Void System.Collections.Generic.List`1<UnityEngine.GameObject>::Add(!0)");
            var vKfs = new VariableDefinition(new ArrayType(kfType)); var vK = new VariableDefinition(m.TypeSystem.Int32); var vL = new VariableDefinition(kfList.FieldType);
            foreach (var v in new[] { vKfs, vK, vL }) row.Body.Variables.Add(v);
            var kNext = r.Create(OpCodes.Ldloc, vK); var kCond = r.Create(OpCodes.Ldloc, vK); var kLoop = r.Create(OpCodes.Ldloc, vKfs);
            r.Emit(OpCodes.Ldarg_0); r.Emit(OpCodes.Call, getTransform); r.Emit(OpCodes.Callvirt, getRoot); r.Emit(OpCodes.Ldc_I4_1); r.Emit(OpCodes.Callvirt, findKfs); r.Emit(OpCodes.Stloc, vKfs);
            r.Emit(OpCodes.Ldc_I4_0); r.Emit(OpCodes.Stloc, vK); r.Emit(OpCodes.Br, kCond);
            r.Append(kLoop); r.Emit(OpCodes.Ldloc, vK); r.Emit(OpCodes.Ldelem_Ref); r.Emit(OpCodes.Ldfld, kfList); r.Emit(OpCodes.Stloc, vL);
            r.Emit(OpCodes.Ldloc, vL); r.Emit(OpCodes.Brfalse, kNext);
            r.Emit(OpCodes.Ldloc, vL); r.Emit(OpCodes.Ldarg_0); r.Emit(OpCodes.Ldfld, tut); r.Emit(OpCodes.Callvirt, getGo); r.Emit(OpCodes.Callvirt, lContains); r.Emit(OpCodes.Brfalse, kNext);
            r.Emit(OpCodes.Ldloc, vL); r.Emit(OpCodes.Ldloc, vEb); r.Emit(OpCodes.Callvirt, getGo); r.Emit(OpCodes.Callvirt, lAdd);
            r.Append(kNext); r.Emit(OpCodes.Ldc_I4_1); r.Emit(OpCodes.Add); r.Emit(OpCodes.Stloc, vK);
            r.Append(kCond); r.Emit(OpCodes.Ldloc, vKfs); r.Emit(OpCodes.Ldlen); r.Emit(OpCodes.Conv_I4); r.Emit(OpCodes.Blt, kLoop);
            r.Emit(OpCodes.Ldarg_0); r.Emit(OpCodes.Ldloc, vEb); r.Emit(OpCodes.Stfld, cheatsBtn);
            // made: uaCheats.enabled = true (the copy's button came disabled: the d-pad skipped it);
            //       uaCheats.transform.parent.gameObject.SetActive(!initialOptions); if (initialOptions) return;
            r.Append(made); r.Emit(OpCodes.Ldfld, cheatsBtn); r.Emit(OpCodes.Ldc_I4_1); r.Emit(OpCodes.Callvirt, setEnabled);
            r.Emit(OpCodes.Ldarg_0); r.Emit(OpCodes.Ldfld, cheatsBtn); r.Emit(OpCodes.Callvirt, getTransform); r.Emit(OpCodes.Callvirt, getParent); r.Emit(OpCodes.Callvirt, getGo);
            r.Emit(OpCodes.Ldarg_0); r.Emit(OpCodes.Ldfld, initial); r.Emit(OpCodes.Ldc_I4_0); r.Emit(OpCodes.Ceq); r.Emit(OpCodes.Callvirt, setActive);
            r.Emit(OpCodes.Ldarg_0); r.Emit(OpCodes.Ldfld, initial); r.Emit(OpCodes.Brtrue, rret);
            // (the shown one is this widget's: the pause menu's and the main menu's each have their own row)
            r.Emit(OpCodes.Ldarg_0); r.Emit(OpCodes.Stsfld, wField);
            r.Emit(OpCodes.Ldarg_0); r.Emit(OpCodes.Ldfld, cheatsBtn); r.Emit(OpCodes.Callvirt, getTransform); r.Emit(OpCodes.Callvirt, getParent); r.Emit(OpCodes.Callvirt, getGo);
            r.Emit(OpCodes.Stsfld, rowField);
            // prev = tut's row active ? tut : beforeToTutorialMenuOption; Link(prev, uaCheats); Link(uaCheats, ExitToMainMenuOption)
            r.Emit(OpCodes.Ldarg_0); r.Emit(OpCodes.Ldfld, tut); r.Emit(OpCodes.Callvirt, getTransform); r.Emit(OpCodes.Callvirt, getParent); r.Emit(OpCodes.Callvirt, getGo);
            r.Emit(OpCodes.Callvirt, activeSelf); r.Emit(OpCodes.Brtrue, tutOn);
            r.Emit(OpCodes.Ldarg_0); r.Emit(OpCodes.Ldfld, before); r.Emit(OpCodes.Br, usePrev);
            r.Append(tutOn); r.Emit(OpCodes.Ldfld, tut);
            r.Append(usePrev);
            r.Emit(OpCodes.Ldarg_0); r.Emit(OpCodes.Ldloc, vPrev); r.Emit(OpCodes.Ldarg_0); r.Emit(OpCodes.Ldfld, cheatsBtn); r.Emit(OpCodes.Ldc_I4_0); r.Emit(OpCodes.Call, link);
            r.Emit(OpCodes.Ldarg_0); r.Emit(OpCodes.Ldarg_0); r.Emit(OpCodes.Ldfld, cheatsBtn); r.Emit(OpCodes.Ldarg_0); r.Emit(OpCodes.Ldfld, exitOpt); r.Emit(OpCodes.Ldc_I4_0); r.Emit(OpCodes.Call, link);
            r.Append(rret);
            ow.Methods.Add(row);
            // at every end of UpdateMenuButtons: this.UaCheatsRow()
            var up = upd.Body.GetILProcessor();
            foreach (var rt in upd.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToList())
            {
                var call0 = up.Create(OpCodes.Ldarg_0);
                up.InsertBefore(rt, call0); up.InsertBefore(rt, up.Create(OpCodes.Call, row));
                foreach (var ins in upd.Body.Instructions) if (ins.Operand == rt && ins != call0) ins.Operand = call0;   // branches to the rret now run the call first
            }
        }
        // 10. unless "keeppc": the Video page's PC-only rows hidden (Window Mode, Resolution, Resolution Mode: the handheld's
        //     screen is one size, always full screen), at every end of ShowVideoValues (which shows them again), and the
        //     d-pad's loop closed over them (Rendering effects back to FPS Counter)
        if (!a.Skip(2).Contains("keeppc"))
        {
            var ow = m.GetType("Gameplay.UI.Others.MenuLogic.OptionsWidget") ?? throw new Exception("no OptionsWidget");
            var ebType = m.GetType("Gameplay.UI.Others.Buttons.EventsButton") ?? throw new Exception("no EventsButton");
            var show = ow.Methods.Single(x => x.Name == "ShowVideoValues");
            var link = ow.Methods.Single(x => x.Name == "LinkButtonsVertical");
            var elems = ow.Fields.Single(f => f.Name == "videoElements");
            var vsyncB = ow.Fields.Single(f => f.Name == "vsyncButton");
            var resModeSel = ow.Fields.Single(f => f.Name == "resolutionModeSelectionElement");
            var getItem = used.Values.OfType<MethodReference>().First(r => r.Name == "get_Item" && r.DeclaringType.FullName.Contains("OptionsWidget/VIDEO_OPTIONS"));
            var setActive = U("System.Void UnityEngine.GameObject::SetActive(System.Boolean)");
            var goTransform = U("UnityEngine.Transform UnityEngine.GameObject::get_transform()");
            var findEb = G("GetComponentInChildren", ebType.FullName, 1);
            var hv = new MethodDefinition("UaVideoHandheld", MethodAttributes.Private | MethodAttributes.HideBySig, m.TypeSystem.Void);
            var vRm = new VariableDefinition(ebType); hv.Body.Variables.Add(vRm);
            var q = hv.Body.GetILProcessor(); var qr = q.Create(OpCodes.Ret);
            foreach (int opt in new[] { 1, 3, 5 })   // VIDEO_OPTIONS: WINDOWMODE, RESOLUTION, RESOLUTIONMODE
            { q.Emit(OpCodes.Ldarg_0); q.Emit(OpCodes.Ldfld, elems); q.Emit(OpCodes.Ldc_I4, opt); q.Emit(OpCodes.Callvirt, getItem); q.Emit(OpCodes.Ldc_I4_0); q.Emit(OpCodes.Callvirt, setActive); }
            q.Emit(OpCodes.Ldarg_0); q.Emit(OpCodes.Ldfld, resModeSel); q.Emit(OpCodes.Ldc_I4_0); q.Emit(OpCodes.Callvirt, setActive);
            // and their labels (buttons of their own): the row below FPS Counter is Rendering effects, the one below that
            // Window Mode (until the loop is closed: then it is FPS Counter again); Resolution's and Resolution Mode's are
            // fields. rm = vsync.navigation.selectOnDown; wm = rm.navigation.selectOnDown; wm hidden unless it is vsync;
            // the two resolution labels hidden; Link(rm, vsync)
            var resB = ow.Fields.Single(f => f.Name == "resolutionButton"); var resModeB = ow.Fields.Single(f => f.Name == "resolutionModeButton");
            var getNav = U("UnityEngine.UI.Navigation UnityEngine.UI.Selectable::get_navigation()");
            var navDown = U("UnityEngine.UI.Selectable UnityEngine.UI.Navigation::get_selectOnDown()");
            var getGo2 = U("UnityEngine.GameObject UnityEngine.Component::get_gameObject()");
            var vNav = new VariableDefinition(getNav.ReturnType); var vR = new VariableDefinition(navDown.ReturnType); var vW = new VariableDefinition(navDown.ReturnType);
            foreach (var v in new[] { vNav, vR, vW }) hv.Body.Variables.Add(v);
            var afterW = q.Create(OpCodes.Ldarg_0);
            q.Emit(OpCodes.Ldarg_0); q.Emit(OpCodes.Ldfld, vsyncB); q.Emit(OpCodes.Call, opImplicit); q.Emit(OpCodes.Brfalse, qr);
            q.Emit(OpCodes.Ldarg_0); q.Emit(OpCodes.Ldfld, vsyncB); q.Emit(OpCodes.Callvirt, getNav); q.Emit(OpCodes.Stloc, vNav);
            q.Emit(OpCodes.Ldloca, vNav); q.Emit(OpCodes.Call, navDown); q.Emit(OpCodes.Stloc, vR);
            q.Emit(OpCodes.Ldloc, vR); q.Emit(OpCodes.Call, opImplicit); q.Emit(OpCodes.Brfalse, qr);
            q.Emit(OpCodes.Ldloc, vR); q.Emit(OpCodes.Callvirt, getNav); q.Emit(OpCodes.Stloc, vNav);
            q.Emit(OpCodes.Ldloca, vNav); q.Emit(OpCodes.Call, navDown); q.Emit(OpCodes.Stloc, vW);
            q.Emit(OpCodes.Ldloc, vW); q.Emit(OpCodes.Call, opImplicit); q.Emit(OpCodes.Brfalse, afterW);
            q.Emit(OpCodes.Ldloc, vW); q.Emit(OpCodes.Ldarg_0); q.Emit(OpCodes.Ldfld, vsyncB); q.Emit(OpCodes.Beq, afterW);
            q.Emit(OpCodes.Ldloc, vW); q.Emit(OpCodes.Callvirt, getGo2); q.Emit(OpCodes.Ldc_I4_0); q.Emit(OpCodes.Callvirt, setActive);
            q.Append(afterW); q.Emit(OpCodes.Ldfld, resB); q.Emit(OpCodes.Callvirt, getGo2); q.Emit(OpCodes.Ldc_I4_0); q.Emit(OpCodes.Callvirt, setActive);
            q.Emit(OpCodes.Ldarg_0); q.Emit(OpCodes.Ldfld, resModeB); q.Emit(OpCodes.Callvirt, getGo2); q.Emit(OpCodes.Ldc_I4_0); q.Emit(OpCodes.Callvirt, setActive);
            q.Emit(OpCodes.Ldloc, vR); q.Emit(OpCodes.Isinst, ebType); q.Emit(OpCodes.Stloc, vRm);
            q.Emit(OpCodes.Ldloc, vRm); q.Emit(OpCodes.Call, opImplicit); q.Emit(OpCodes.Brfalse, qr);
            q.Emit(OpCodes.Ldarg_0); q.Emit(OpCodes.Ldloc, vRm); q.Emit(OpCodes.Ldarg_0); q.Emit(OpCodes.Ldfld, vsyncB); q.Emit(OpCodes.Ldc_I4_0); q.Emit(OpCodes.Call, link);
            q.Append(qr);
            ow.Methods.Add(hv);
            var sp = show.Body.GetILProcessor();
            foreach (var rt in show.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToList())
            {
                var c0 = sp.Create(OpCodes.Ldarg_0);
                sp.InsertBefore(rt, c0); sp.InsertBefore(rt, sp.Create(OpCodes.Call, hv));
                foreach (var ins in show.Body.Instructions) if (ins.Operand == rt && ins != c0) ins.Operand = c0;
            }
        }
        // 8. by hand only: the APK's entry is overwritten in place (apkput.py), so the assembly must keep the original's
        //    length. When the additions push it past that, the longest literal messages passed straight to UnityEngine.Debug's
        //    Log/LogWarning/LogError (each used once; never shown to players) become "" until it fits; it is then
        //    padded with zeros to the exact length (past the PE's last section, which Mono ignores). The setup's form
        //    writes the assembly as it comes out (pmu builds the APK from it).
        long want = new System.IO.FileInfo(a[0]).Length;
        byte[] Bytes() { using var ms = new System.IO.MemoryStream(); asm.Write(ms); return ms.ToArray(); }
        var outBytes = Bytes();
        if (!setup && outBytes.Length > want)
        {
            var strUses = new System.Collections.Generic.Dictionary<string, int>();
            var logs = new System.Collections.Generic.List<Instruction>();
            foreach (var t in m.GetTypes())
                foreach (var me in t.Methods.Where(x => x.HasBody))
                    foreach (var ins in me.Body.Instructions.Where(i => i.OpCode == OpCodes.Ldstr))
                    {
                        var str = (string)ins.Operand;
                        strUses[str] = strUses.TryGetValue(str, out var c) ? c + 1 : 1;
                        if (ins.Next != null && ins.Next.OpCode == OpCodes.Call && ins.Next.Operand is MethodReference lm && lm.DeclaringType.FullName == "UnityEngine.Debug"
                            && (lm.Name == "Log" || lm.Name == "LogWarning" || lm.Name == "LogError") && lm.Parameters.Count == 1)
                            logs.Add(ins);
                    }
            foreach (var ins in logs.Where(i => strUses[(string)i.Operand] == 1).OrderByDescending(i => ((string)i.Operand).Length))
            {
                if (outBytes.Length <= want) break;
                Console.WriteLine($"blas43: log message blanked to fit: \"{(string)ins.Operand}\"");
                ins.Operand = "";
                outBytes = Bytes();
            }
            if (outBytes.Length > want) throw new Exception($"{outBytes.Length} bytes, more than the original's {want}");
        }
        if (!setup && outBytes.Length < want) Array.Resize(ref outBytes, (int)want);
        System.IO.File.WriteAllBytes(a[1], outBytes);
        Console.WriteLine($"{(setup ? "ok   blas43: Assembly-CSharp.dll: " : "blas43: ")}{(all ? "the world and the UI" : "the world (the UI 640x360)")} at 640x{h}: quads {string.Join(", ", quads.Select(q => q.Name))} stretched by {h / 360f:0.####}"
            + (all ? "; menus filled" : "") + (fps ? "; VSync shown as FPS Counter" : ""));
        return 0;
    }
}
