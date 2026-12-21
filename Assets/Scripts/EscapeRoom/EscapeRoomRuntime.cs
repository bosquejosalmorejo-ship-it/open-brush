using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using TMPro;

namespace TiltBrush.EscapeRoom {
    // All original brushes and editing tools remain in place. Only play intercepts stock controls.
    public sealed class EscapeRoomRuntime : MonoBehaviour {
        static EscapeRoomRuntime instance;
        readonly List<AdminPanel> admins = new List<AdminPanel>();
        readonly List<EscapeRoomBody> bodies = new List<EscapeRoomBody>();
        readonly Queue<RoomRule> pending = new Queue<RoomRule>();
        readonly Dictionary<RoomObjectData,List<Stroke>> membership = new Dictionary<RoomObjectData,List<Stroke>>();
        RoomDocument document = new RoomDocument();
        List<Stroke> selected = new List<Stroke>();
        RoomObjectData current, recording;
        RoomRule editingRule;
        int menuPage;
        bool menuWasPressed;
        string status="", pendingLoadPath;
        bool renaming, consumeUntilRelease, gripWasDown, previousWorldLock;
        string nameBuffer="";
        Transform recordHand;
        Vector3 recordOrigin;
        Quaternion recordRotation;
        float recordStart,nextSample;
        bool recordStarted;
        Transform playHand;
        bool handPinched;
        bool handMode;
        int touchFrame;
        EscapeRoomBody held;
        TrTransform scenePose;
        public bool Playing {get;private set;}
        static EscapeRoomRuntime Get() {
            if(instance==null) instance=new GameObject("EscapeBrushRuntime").AddComponent<EscapeRoomRuntime>();
            return instance;
        }
        public static void RegisterAdmin(AdminPanel panel) {
            var r=Get();if(!r.admins.Contains(panel))r.admins.Add(panel);
        }
        public static bool BeforeControls() {
            if(InputManager.m_Instance==null||SelectionManager.m_Instance==null||SketchMemoryScript.m_Instance==null||
                SketchControlsScript.m_Instance==null||App.Instance.IsLoading()) return false;
            return Get().Tick();
        }
        static List<Stroke> ActiveStrokes() => SketchMemoryScript.AllStrokes()
            .Where(s=>s.IsGeometryEnabled&&s.Canvas!=null&&s.Canvas.gameObject.activeInHierarchy&&s.m_ControlPoints!=null&&s.m_ControlPoints.Length>0).ToList();
        static string Signature(Stroke s)=>s.m_BrushGuid.ToString("N")+":"+s.HeadTimestampMs+":"+s.m_ControlPoints.Length;
        static string Key(Stroke s,List<Stroke> list)=>list.IndexOf(s)+"|"+Signature(s);
        static Stroke Resolve(string key,List<Stroke> list) {
            var parts=key.Split(new[]{'|'},2);if(parts.Length!=2)return null;
            if(int.TryParse(parts[0],out int i)&&i>=0&&i<list.Count&&Signature(list[i])==parts[1])return list[i];
            var matches=list.Where(s=>Signature(s)==parts[1]).Take(2).ToList();
            return matches.Count==1?matches[0]:null;
        }
        // Sidecar is written only after the native save succeeds; the .tilt itself stays unmodified.
        public static void OnSketchSaved(string path) {
            if(instance==null||instance.Playing||string.IsNullOrEmpty(path))return;
            instance.Save(path);
        }
        public static void OnSketchLoaded(string path) {
            var r=Get();
            r.ClearRoom();
            r.pendingLoadPath=path??"";
        }
        public static void OnSketchCleared() {
            if(instance!=null)instance.ClearRoom();
        }
        void ClearRoom() {
            if(Playing)StopPlay();
            membership.Clear();document=new RoomDocument();selected.Clear();
            current=null;editingRule=null;recording=null;renaming=false;pendingLoadPath=null;status="";
        }
        void Save(string path) {
            try {
                var strokes=ActiveStrokes();
                var valid=new RoomDocument();
                foreach(var pair in membership) {
                    if(pair.Value.Count==0||!pair.Value.All(strokes.Contains))continue;
                    pair.Key.strokes=pair.Value.Select(s=>Key(s,strokes)).ToList();
                    valid.objects.Add(pair.Key);
                }
                string dest=path+".escape.json",tmp=dest+".tmp";
                File.WriteAllText(tmp,JsonUtility.ToJson(valid,true));
                if(File.Exists(dest))File.Replace(tmp,dest,null);
                else File.Move(tmp,dest);
                status="Escape room saved";
            }catch(Exception ex){status="Escape room save failed";Debug.LogException(ex);}
        }
        void LoadPending() {
            if(pendingLoadPath==null)return;
            string path=pendingLoadPath;pendingLoadPath=null;
            try {
                if(string.IsNullOrEmpty(path)||!File.Exists(path+".escape.json"))return;
                var loaded=JsonUtility.FromJson<RoomDocument>(File.ReadAllText(path+".escape.json"));
                if(loaded==null||loaded.version!=1||loaded.objects==null)return;
                var all=ActiveStrokes();var used=new HashSet<Stroke>();
                foreach(var o in loaded.objects) {
                    if(o.strokes==null)continue;
                    var group=o.strokes.Select(k=>Resolve(k,all)).ToList();
                    if(group.Count==0||group.Any(s=>s==null||used.Contains(s)))continue;
                    document.objects.Add(o);membership[o]=group;used.UnionWith(group);
                }
                status="Escape room loaded";
            }catch(Exception ex){status="Escape room load failed";Debug.LogException(ex);}
        }
        void UpdateSelection() {
            var s=SelectionManager.m_Instance;
            if(s.SelectionToolIsHot)return;
            var now=s.SelectedStrokes.ToList();
            if(now.Count==selected.Count&&now.All(selected.Contains))return;
            selected=now;menuPage=0;editingRule=null;renaming=false;recording=null;current=null;
            if(now.Count>0) current=membership.FirstOrDefault(p=>p.Value.Count==now.Count&&now.All(p.Value.Contains)).Key;
        }
        RoomObjectData EnsureCurrent() {
            if(current!=null)return current;
            if(selected.Count==0)return null;
            if(membership.Any(p=>p.Value.Any(selected.Contains))) {
                status="Select the whole existing object";return null;
            }
            current=new RoomObjectData{name="Object "+(document.objects.Count+1)};
            document.objects.Add(current);membership[current]=new List<Stroke>(selected);
            return current;
        }
        void StartPlay() {
            if(Playing)return;
            if(recording!=null){status="Stop recording first";return;}
            if(PointerManager.m_Instance.IsMainPointerProcessingLine()){status="Release drawing trigger and retry";return;}
            SelectionManager.m_Instance.ClearActiveSelection();
            selected.Clear();current=null;editingRule=null;renaming=false;
            var all=ActiveStrokes();
            if(all.Count==0){status="Draw something first";return;}
            var controls=SketchControlsScript.m_Instance;
            scenePose=App.Scene.Pose;
            previousWorldLock=controls.m_DisableWorldGrabbing;
            controls.m_DisableWorldGrabbing=true;
            PanelManager.m_Instance.SetVisible(false);
            PointerManager.m_Instance.RequestPointerRendering(false);
            Playing=true;status="Escape room running";gripWasDown=true;handPinched=false;
            try {
                var used=new HashSet<Stroke>();
                foreach(var pair in membership) {
                    var strokes=pair.Value.Where(all.Contains).Where(s=>!used.Contains(s)).ToList();
                    if(strokes.Count!=pair.Value.Count||strokes.Count==0)continue;
                    MakeBody(pair.Key,strokes);used.UnionWith(strokes);
                }
                foreach(var s in all.Where(s=>!used.Contains(s)))
                    MakeBody(new RoomObjectData{name="Static drawing"},new List<Stroke>{s});
                Physics.SyncTransforms();
                foreach(var b in bodies)b.Fire(RoomEvent.Start,null);
                ProcessRules();
                status="Running: "+bodies.Count+" objects, "+bodies.Count(b=>b.data.physics)+" dynamic";
            }catch(Exception ex){Debug.LogException(ex);StopPlay();status="Could not start escape room";}
        }
        void MakeBody(RoomObjectData data,List<Stroke> strokes) {
            var b=new GameObject("Escape: "+data.name).AddComponent<EscapeRoomBody>();
            bodies.Add(b);b.Build(this,data,strokes);
        }
        void StopPlay() {
            Playing=false;held=null;pending.Clear();
            foreach(var b in bodies) {
                if(b==null)continue;
                try{b.Restore();}catch(Exception ex){Debug.LogException(ex);}
                Destroy(b.gameObject);
            }
            bodies.Clear();
            SketchControlsScript.m_Instance.m_DisableWorldGrabbing=previousWorldLock;
            PanelManager.m_Instance.SetVisible(true);
            PointerManager.m_Instance.RequestPointerRendering(true);
            consumeUntilRelease=true;status="Test finished";
            // No camera teleport, no recenter and no reload.
        }
        public void Enqueue(RoomRule r){if(pending.Count<128)pending.Enqueue(r);}
        void ProcessRules() {
            int budget=64;
            while(budget-->0&&pending.Count>0) {
                var r=pending.Dequeue();
                if(r.action==RoomAction.Complete){status="Escape room completed!";continue;}
                var target=bodies.Find(b=>b.data.id==r.targetId);
                if(target==null)continue;
                if(r.action==RoomAction.Hide)target.SetVisible(false);
                else if(r.action==RoomAction.Show)target.SetVisible(true);
                else if(r.action==RoomAction.Animate)target.Animate();
            }
        }
        void PlayInput(Transform hand,bool grip,bool press) {
            // Freeze artificial navigation, never alter the physical HMD tracking pose.
            if(!TrTransform.Approximately(App.Scene.Pose,scenePose))App.Scene.Pose=scenePose;
            if(grip&&!gripWasDown) {
                held=bodies.Where(b=>b.data.grabbable&&b.visible)
                    .OrderBy(b=>b.DistanceTo(hand.position)).FirstOrDefault();
                if(held!=null&&held.DistanceTo(hand.position)<.09f*App.METERS_TO_UNITS)held.BeginGrab(hand);
                else held=null;
            }
            if(!grip&&gripWasDown&&held!=null){held.Release();held=null;}
            gripWasDown=grip;
            if(press) {
                foreach(var h in Physics.RaycastAll(hand.position,hand.forward,4*App.METERS_TO_UNITS).OrderBy(h=>h.distance)) {
                    var b=h.collider.GetComponentInParent<EscapeRoomBody>();
                    if(b!=null){b.Fire(RoomEvent.Press,null);break;}
                }
            }
            ProcessRules();
        }
        void Record(Transform hand) {
            if(recording!=null){recording=null;status="Animation recorded";return;}
            recording=EnsureCurrent();if(recording==null)return;
            recording.animation.Clear();recordHand=hand;recordStart=Time.unscaledTime+3f;nextSample=0;recordStarted=false;status="3";
        }
        void Sample() {
            if(recording==null||recordHand==null)return;
            float t=Time.unscaledTime-recordStart;
            if(t<0){status="Recording in "+Mathf.CeilToInt(-t);return;}
            if(!recordStarted){recordStarted=true;recordOrigin=recordHand.position;recordRotation=recordHand.rotation;recording.animation.Add(new RoomKey());status="Recording animation";}
            if(t<nextSample)return;nextSample=t+.05f;
            recording.animation.Add(new RoomKey{time=t,
                position=Quaternion.Inverse(recordRotation)*(recordHand.position-recordOrigin)/App.METERS_TO_UNITS,
                rotation=Quaternion.Inverse(recordRotation)*recordHand.rotation});
            if(t>30){recording=null;status="Animation recorded (30s)";}
        }
        static string Flag(bool v)=>v?"ON":"OFF";
        RoomObjectData NextTarget(string id) {
            int i=document.objects.FindIndex(o=>o.id==id);
            return document.objects.Count==0?null:document.objects[(i+1)%document.objects.Count];
        }
        string ObjectName(string id)=>document.objects.Find(o=>o.id==id)?.name??"Any / choose object";
        sealed class Row {
            public string label;public Action click;
            public Row(string label,Action click=null){this.label=label;this.click=click;}
        }
        readonly List<TextMeshPro> texts=new List<TextMeshPro>();
        readonly List<GameObject> backgrounds=new List<GameObject>();
        GameObject menu;Material bgMaterial;
        List<Row> Rows(Transform hand) {
            var rows=new List<Row>();
            rows.Add(new Row(Playing?"STOP (or Undo)":"PLAY - Escape room",()=>{if(Playing)StopPlay();else StartPlay();}));
            if(Playing){rows.Add(new Row("ESCAPE BRUSH | LIVE"));rows.Add(new Row(status));rows.Add(new Row("Pinch to grab / release"));return rows;}
            if(selected.Count==0){rows.Add(new Row("Select strokes to edit properties"));if(!string.IsNullOrEmpty(status))rows.Add(new Row(status));return rows;}
            var d=current;
            if(renaming) {
                rows.Add(new Row("Name: "+nameBuffer));
                foreach(var letter in "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789 ") {
                    char l=letter;
                    rows.Add(new Row(l==' '?"Space":l.ToString(),()=>{if(nameBuffer.Length<24)nameBuffer+=l;}));
                }
                rows.Add(new Row("Backspace",()=>{if(nameBuffer.Length>0)nameBuffer=nameBuffer.Substring(0,nameBuffer.Length-1);}));
                rows.Add(new Row("OK",()=>{if(current!=null&&!string.IsNullOrWhiteSpace(nameBuffer))current.name=nameBuffer.Trim();renaming=false;}));
                return rows;
            }
            rows.Add(new Row(d?.name??"Selected strokes ("+selected.Count+")",()=>{if(EnsureCurrent()!=null){nameBuffer=current.name;renaming=true;}}));
            rows.Add(new Row("Grabbable "+Flag(d?.grabbable??false),()=>{var o=EnsureCurrent();if(o!=null)o.grabbable=!o.grabbable;}));
            rows.Add(new Row("Physics "+Flag(d?.physics??false),()=>{var o=EnsureCurrent();if(o!=null)o.physics=!o.physics;}));
            rows.Add(new Row("Hitbox "+Flag(d?.hitbox??true),()=>{var o=EnsureCurrent();if(o!=null)o.hitbox=!o.hitbox;}));
            if(d?.physics==true)rows.Add(new Row("Gravity "+Flag(d.gravity),()=>d.gravity=!d.gravity));
            if(d?.physics==true)rows.Add(new Row("Mass: "+d.mass.ToString("0.0")+" kg",()=>d.mass=d.mass>=5f?.5f:d.mass+.5f));
            rows.Add(new Row("Visible at start "+Flag(d?.initiallyVisible??true),()=>{var o=EnsureCurrent();if(o!=null)o.initiallyVisible=!o.initiallyVisible;}));
            rows.Add(new Row(recording!=null?(recordStarted?"Stop recording":status):"Record animation (3s)",()=>Record(hand)));
            if(d!=null&&d.animation.Count>1)rows.Add(new Row("Auto animate "+Flag(d.rules.Any(r=>r.when==RoomEvent.Start&&r.action==RoomAction.Animate&&r.targetId==d.id)),()=>{var rule=d.rules.FirstOrDefault(r=>r.when==RoomEvent.Start&&r.action==RoomAction.Animate&&r.targetId==d.id);if(rule!=null)d.rules.Remove(rule);else d.rules.Add(new RoomRule{when=RoomEvent.Start,action=RoomAction.Animate,targetId=d.id});}));
            if(editingRule==null) {
                rows.Add(new Row("Add event",()=>{if(EnsureCurrent()!=null){editingRule=new RoomRule();current.rules.Add(editingRule);}}));
                if(d!=null)foreach(var rule in d.rules) {
                    var r=rule;rows.Add(new Row(r.when+" > "+r.action,()=>editingRule=r));
                }
            }else {
                var r=editingRule;
                rows.Add(new Row("When: "+r.when,()=>r.when=(RoomEvent)(((int)r.when+1)%5)));
                if(r.when==RoomEvent.Contact)rows.Add(new Row("Touches: "+ObjectName(r.otherId),()=>r.otherId=NextTarget(r.otherId)?.id));
                rows.Add(new Row("Action: "+r.action,()=>r.action=(RoomAction)(((int)r.action+1)%4)));
                if(r.action!=RoomAction.Complete)rows.Add(new Row("Target: "+ObjectName(r.targetId),()=>r.targetId=NextTarget(r.targetId)?.id));
                rows.Add(new Row("Once "+Flag(r.once),()=>r.once=!r.once));
                rows.Add(new Row("OK",()=>editingRule=null));
                rows.Add(new Row("Delete event",()=>{current.rules.Remove(r);editingRule=null;}));
            }
            if(!string.IsNullOrEmpty(status))rows.Add(new Row(status));
            return rows;
        }
        void InitMenu() {
            if(menu!=null)return;
            menu=new GameObject("EscapeRoomControls");
            var shader=Shader.Find("Universal Render Pipeline/Unlit")??Shader.Find("Unlit/Color");
            if(shader!=null) {
                bgMaterial=new Material(shader);
                if(bgMaterial.HasProperty("_BaseColor"))bgMaterial.SetColor("_BaseColor",new Color(.045f,.09f,.14f));
                else bgMaterial.color=new Color(.045f,.09f,.14f);
            }
        }
        void EnsureRows(int count) {
            while(texts.Count<count) {
                var q=GameObject.CreatePrimitive(PrimitiveType.Quad);
                q.name="EscapeButton";q.transform.SetParent(menu.transform,false);
                Destroy(q.GetComponent<Collider>());
                if(bgMaterial!=null)q.GetComponent<Renderer>().sharedMaterial=bgMaterial;
                backgrounds.Add(q);
                var go=new GameObject("Label");go.transform.SetParent(menu.transform,false);
                var t=go.AddComponent<TextMeshPro>();
                var font=Resources.FindObjectsOfTypeAll<TMP_FontAsset>().FirstOrDefault(f=>f!=null&&f.HasCharacter('A')&&f.HasCharacter('a')&&f.HasCharacter('0'));
                if(font!=null){t.font=font;t.fontSharedMaterial=font.material;}
                t.fontSize=1.8f;
                t.alignment=TextAlignmentOptions.Center;t.color=Color.white;
                t.textWrappingMode = TextWrappingModes.NoWrap;t.rectTransform.sizeDelta=new Vector2(3.0f,.33f);texts.Add(t);
            }
        }
        bool RenderAndInput(List<Row> rows,Transform hand,bool press) {
            InitMenu();
            if(!renaming&&!Playing&&rows.Count>8) {
                var first=rows[0];var rest=rows.Skip(1).ToList();
                int pages=Mathf.CeilToInt(rest.Count/6f);
                menuPage=Mathf.Clamp(menuPage,0,pages-1);
                rows=new List<Row>{first};
                rows.AddRange(rest.Skip(menuPage*6).Take(6));
                rows.Add(new Row("Next page "+(menuPage+1)+"/"+pages,()=>menuPage=(menuPage+1)%pages));
            } else if(rows.Count<=8)menuPage=0;
            var panel=admins.FirstOrDefault(p=>p!=null&&p.isActiveAndEnabled&&p.gameObject.activeInHierarchy);
            
            menu.SetActive(true);
            var anchor=InputManager.Wand.Transform;
            var head=ViewpointScript.Head;
            float units=App.METERS_TO_UNITS;
            Vector3 center=anchor.position+head.up*.12f*units+head.forward*.12f*units;
            var direction=center-head.position;
            if(direction.sqrMagnitude<.0001f)direction=anchor.forward;
            menu.transform.SetPositionAndRotation(center,Quaternion.LookRotation(direction,Vector3.up));
            menu.transform.localScale=Vector3.one*units;
            bool keyboard=renaming&&!Playing;
            int cols=6;float w=keyboard?.054f:.32f,h=.040f;
            EnsureRows(rows.Count);
            var ray=new Ray(hand.position,hand.forward);
            if(AndroidXRHandBridge.TryGetMenuRay(out Ray handRay))ray=handRay;var plane=new Plane(menu.transform.forward,center);
            bool intersect=plane.Raycast(ray,out float dist)&&dist<2f*units;
            Vector3 local=intersect?menu.transform.InverseTransformPoint(ray.GetPoint(dist)):Vector3.one*100;
            bool hover=false;Action clicked=null;
            for(int i=0;i<texts.Count;i++) {
                bool active=i<rows.Count;
                texts[i].gameObject.SetActive(active);backgrounds[i].SetActive(active);
                if(!active)continue;
                int gridIndex=i-2;
                bool full=keyboard&&(i<2||i>=rows.Count-2);
                int row=keyboard?(i<2?i:i>=rows.Count-2?9+i-(rows.Count-2):2+gridIndex/cols):i;
                float x=keyboard&&!full?((gridIndex%cols)-(cols-1)/2f)*w:0;
                float y=-row*h,width=full?.32f:w;
                backgrounds[i].transform.localPosition=new Vector3(x,y,.002f);
                backgrounds[i].transform.localScale=new Vector3(width-.003f,h-.002f,1);
                var t=texts[i];t.text=rows[i].label;t.transform.localPosition=new Vector3(x,y,-.008f);
                t.transform.localRotation=Quaternion.identity;t.transform.localScale=Vector3.one*.1f;
                t.rectTransform.sizeDelta=new Vector2((width-.008f)*10f,(h-.003f)*10f);
                t.enableAutoSizing=true;t.fontSizeMin=.7f;t.fontSizeMax=1.8f;
                bool over=intersect&&Mathf.Abs(local.x-x)<width*.5f&&Mathf.Abs(local.y-y)<h*.5f&&rows[i].click!=null;
                t.color=over?new Color(.4f,1,.75f):Color.white;
                if(over){hover=true;if(press)clicked=rows[i].click;}
                if(bgMaterial!=null){var renderer=backgrounds[i].GetComponent<Renderer>();var block=new MaterialPropertyBlock();var color=over?new Color(.10f,.48f,.65f):i==0?(Playing?new Color(.65f,.12f,.18f):new Color(.06f,.40f,.25f)):rows[i].click==null?new Color(.025f,.055f,.09f):new Color(.075f,.13f,.23f);block.SetColor("_BaseColor",color);block.SetColor("_Color",color);renderer.SetPropertyBlock(block); }
            }
            if(clicked!=null)clicked();
            return hover;
        }
        bool Tick() {
            bool trackedHand=AndroidXRHandBridge.RightTracked;
            if((!InputManager.Brush.IsTrackedObjectValid||!InputManager.Wand.IsTrackedObjectValid)&&!(Playing&&trackedHand)) {
                if(held!=null){held.Release();held=null;}
                if(menu!=null)menu.SetActive(false);
                return Playing;
            }
            var hand=InputManager.m_Instance.GetBrushControllerAttachPoint();
            handMode=Playing&&trackedHand&&AndroidXRHandBridge.UseHand(true);
            if(handMode&&AndroidXRHandBridge.TryGetHandVisualPose(true,out Pose pose)){
                if(playHand==null)playHand=new GameObject("Escape hand anchor").transform;
                playHand.SetPositionAndRotation(pose.position,pose.rotation);hand=playHand;
            }
            if(hand==null)return Playing;
            bool press=InputManager.m_Instance.GetCommandDown(InputManager.SketchCommands.Activate);
            bool pressed=InputManager.m_Instance.GetCommand(InputManager.SketchCommands.Activate);
            if(handMode){float pinch=AndroidXRHandBridge.HandPinchValue(true);bool next=pinch>(handPinched?.55f:.75f);press=next&&!handPinched;pressed=next;handPinched=next;}else handPinched=false;
            if(!Playing){LoadPending();UpdateSelection();Sample();}
            bool wasPlaying=Playing;
            bool hover=RenderAndInput(Rows(hand),hand,press||(pressed&&!menuWasPressed));
            menuWasPressed=pressed;
            if(hover&&pressed)consumeUntilRelease=true;
            if(!pressed)consumeUntilRelease=false;
            if(Playing) {
                if(InputManager.m_Instance.GetCommandDown(InputManager.SketchCommands.Undo)){StopPlay();return true;}
                PanelManager.m_Instance.UpdatePanels();
                PlayInput(hand,handMode?pressed&&!hover:InputManager.Brush.GetControllerGrip(),press&&!hover);
                if(handMode&&press&&!hover&&held==null){var tip=AndroidXRHandBridge.RightIndexTipPosition;var near=bodies.Where(b=>b.visible).OrderBy(b=>b.DistanceTo(tip)).FirstOrDefault();if(near!=null&&near.DistanceTo(tip)<.04f*App.METERS_TO_UNITS)near.Fire(RoomEvent.Press,null);}
                
                return true;
            }
            return wasPlaying||consumeUntilRelease||hover;
        }
    }
}
