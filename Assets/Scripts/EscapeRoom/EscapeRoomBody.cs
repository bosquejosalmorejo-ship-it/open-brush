// Escape Brush prototype. Original Open Brush brush geometry remains the renderer.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace TiltBrush.EscapeRoom {
    public enum RoomEvent { Contact, Grab, Release, Press, Start }
    public enum RoomAction { Hide, Show, Animate, Complete }
    [Serializable] public sealed class RoomRule {
        public RoomEvent when;
        public string otherId, targetId;
        public RoomAction action;
        public bool once = true;
    }
    [Serializable] public sealed class RoomKey {
        public float time;
        public Vector3 position;
        public Quaternion rotation = Quaternion.identity;
    }
    [Serializable] public sealed class RoomObjectData {
        public string id = Guid.NewGuid().ToString("N"), name = "Object";
        public bool hitbox = true, grabbable, physics, gravity = true, initiallyVisible = true;
        public float mass = 1;
        public List<string> strokes = new List<string>();
        public List<RoomRule> rules = new List<RoomRule>();
        public List<RoomKey> animation = new List<RoomKey>();
    }
    [Serializable] public sealed class RoomDocument {
        public int version = 1;
        public List<RoomObjectData> objects = new List<RoomObjectData>();
        public List<EscapeWallData> walls = new List<EscapeWallData>();
    }

    // Temporary physics proxy. Static artwork still receives solid colliders.
    public sealed class EscapeRoomBody : MonoBehaviour {
        public RoomObjectData data;
        public EscapeRoomRuntime room;
        public Rigidbody body;
        public bool visible = true;
        public bool held;
        Vector3 initialPosition;
        Quaternion initialRotation;
        readonly List<StrokeVisual> visuals = new List<StrokeVisual>();
        readonly List<Collider> shapes = new List<Collider>();
        readonly HashSet<RoomRule> fired = new HashSet<RoomRule>();
        readonly HashSet<EscapeRoomBody> heldContacts = new HashSet<EscapeRoomBody>();
        float animationTime = -1;
        Vector3 holdOffset, previousHand, throwVelocity;
        Quaternion holdRotation;
        Transform hand;
        sealed class StrokeVisual {
            public Stroke source;
            public TrTransform canvasPose, applied = TrTransform.identity;
            public Transform originalParent;
            public Vector3 localPosition, localScale;
            public Quaternion localRotation;
            public bool hidden;
        }
        public void Build(EscapeRoomRuntime owner, RoomObjectData properties, List<Stroke> strokes) {
            room = owner; data = properties;
            var points = strokes.SelectMany(s => s.m_ControlPoints.Select(p => s.Canvas.transform.TransformPoint(p.m_Pos))).ToList();
            if(points.Count == 0) throw new InvalidOperationException("Empty stroke selection");
            var bounds = new Bounds(points[0], Vector3.zero);
            foreach(var p in points) bounds.Encapsulate(p);
            transform.position = initialPosition = bounds.center;
            initialRotation = transform.rotation;
            foreach(var s in strokes) {
                var v = new StrokeVisual {source = s, canvasPose = s.Canvas.Pose};
                if(s.m_Object != null) {
                    var t = s.m_Object.transform;
                    v.originalParent = t.parent; v.localPosition = t.localPosition;
                    v.localScale = t.localScale; v.localRotation = t.localRotation;
                }
                visuals.Add(v);
                if(data.hitbox || data.physics || data.grabbable || data.rules.Count > 0) AddStrokeColliders(s);
            }
            if(data.physics || data.grabbable || data.animation.Count > 1) {
                body = gameObject.AddComponent<Rigidbody>();
                body.mass = Mathf.Max(.05f, data.mass);
                body.isKinematic = true; body.useGravity = false;
                body.interpolation = RigidbodyInterpolation.Interpolate;
                body.solverIterations = 12;
                body.solverVelocityIterations = 6;
                body.maxDepenetrationVelocity = 2f * App.METERS_TO_UNITS;
            }
            SetVisible(data.initiallyVisible);
            ConfigureBody();
        }
        void AddStrokeColliders(Stroke s) {
            var p = s.m_ControlPoints;
            if(p == null || p.Length == 0) return;
            float radius = Mathf.Max(.003f * App.METERS_TO_UNITS,
                Mathf.Abs(s.SizeInRoomSpace) * .5f);
            int step = Mathf.Max(1, Mathf.CeilToInt((p.Length-1)/48f));
            if(p.Length == 1) { AddCapsule(s.Canvas.transform.TransformPoint(p[0].m_Pos),s.Canvas.transform.TransformPoint(p[0].m_Pos),radius); return; }
            for(int i=0;i<p.Length-1;i+=step)
                AddCapsule(s.Canvas.transform.TransformPoint(p[i].m_Pos),s.Canvas.transform.TransformPoint(p[Mathf.Min(i+step,p.Length-1)].m_Pos),radius);
        }
        void AddCapsule(Vector3 a, Vector3 b, float radius) {
            var child = new GameObject("EscapeHitbox");
            child.transform.SetParent(transform,false);
            child.transform.position = (a+b)*.5f;
            if((b-a).sqrMagnitude > 1e-8f) child.transform.rotation = Quaternion.FromToRotation(Vector3.up,b-a);
            var c = child.AddComponent<CapsuleCollider>();
            c.radius = radius; c.height = Mathf.Max(2*radius,Vector3.Distance(a,b)+2*radius);
            shapes.Add(c);
        }
        void ConfigureBody() {
            if(body == null) return;
            bool dynamicBody = data.physics && !held && animationTime < 0 && visible;
            if(!dynamicBody)body.collisionDetectionMode=CollisionDetectionMode.ContinuousSpeculative;
            body.isKinematic = !dynamicBody;
            body.useGravity = false; // Open Brush world uses 10 units per metre.
            body.collisionDetectionMode = dynamicBody ? CollisionDetectionMode.ContinuousDynamic : CollisionDetectionMode.ContinuousSpeculative;
            if(dynamicBody)body.WakeUp();
        }
        public void SetVisible(bool show) {
            visible = show;
            foreach(var v in visuals) {
                if(v.hidden == !show) continue;
                v.source.Hide(!show); v.hidden = !show;
            }
            foreach(var c in shapes) { c.enabled = show && (data.hitbox || data.physics || data.grabbable || data.rules.Count > 0); c.isTrigger = !data.hitbox; }
            ConfigureBody();
        }
        public float DistanceTo(Vector3 point) {
            if(!visible) return float.PositiveInfinity;
            float d = float.PositiveInfinity;
            foreach(var c in shapes)
                d = Mathf.Min(d,Vector3.Distance(point,c.enabled?c.ClosestPoint(point):c.transform.position));
            return d;
        }
        public void BeginGrab(Transform controller) {
            if(!data.grabbable || !visible || held || body==null) return;
            held=true; hand=controller; animationTime=-1;
            holdOffset=hand.InverseTransformPoint(transform.position);
            holdRotation=Quaternion.Inverse(hand.rotation)*transform.rotation;
            previousHand=hand.position; throwVelocity=Vector3.zero; heldContacts.Clear();
            ConfigureBody(); Fire(RoomEvent.Grab,null);
        }
        public void Release(bool impartVelocity = true) {
            if(!held) return;
            held=false; hand=null; ConfigureBody();
            if(body!=null && !body.isKinematic)
                body.linearVelocity=impartVelocity?Vector3.ClampMagnitude(throwVelocity,5*App.METERS_TO_UNITS):Vector3.zero;
            Fire(RoomEvent.Release,null);
        }
        public void IgnoreHand(Collider c, bool ignore) {
            foreach(var shape in shapes) if(shape!=null && c!=null) Physics.IgnoreCollision(shape,c,ignore);
        }
        public void Animate() {
            if(data.animation.Count < 2 || body == null || held) return;
            animationTime=0; ConfigureBody();
        }
        void FixedUpdate() {
            if(room==null || !room.Playing || body==null || !visible) return;
            if(held && hand!=null) {
                Vector3 goal=hand.TransformPoint(holdOffset), delta=goal-body.position;
                var now = new HashSet<EscapeRoomBody>();
                if(delta.sqrMagnitude>1e-8f && data.hitbox &&
                    body.SweepTest(delta.normalized,out RaycastHit hit,delta.magnitude,QueryTriggerInteraction.Ignore)) {
                    goal=body.position+delta.normalized*Mathf.Max(0,hit.distance-.002f*App.METERS_TO_UNITS);
                    var other=hit.collider.GetComponentInParent<EscapeRoomBody>();
                    if(other!=null&&other!=this) {
                        now.Add(other);
                        if(!heldContacts.Contains(other)) {Fire(RoomEvent.Contact,other.data.id);other.Fire(RoomEvent.Contact,data.id);}
                    }
                }
                heldContacts.Clear(); heldContacts.UnionWith(now);
                body.MovePosition(goal); body.MoveRotation(hand.rotation*holdRotation);
                throwVelocity=Vector3.Lerp(throwVelocity,(hand.position-previousHand)/Mathf.Max(Time.fixedDeltaTime,.001f),.45f);
                previousHand=hand.position;
            } else if(animationTime>=0) {
                animationTime+=Time.fixedDeltaTime;
                var keys=data.animation; int j=1;
                while(j<keys.Count-1 && keys[j].time<animationTime) j++;
                var a=keys[j-1];var b=keys[j];
                float u=Mathf.InverseLerp(a.time,b.time,animationTime);
                body.MovePosition(initialPosition+initialRotation*Vector3.Lerp(a.position,b.position,u)*App.METERS_TO_UNITS);
                body.MoveRotation(initialRotation*Quaternion.Slerp(a.rotation,b.rotation,u));
                if(animationTime>=keys[keys.Count-1].time) {animationTime=-1;ConfigureBody();}
            } else if(!body.isKinematic && data.gravity) {
                body.AddForce(Vector3.down*9.81f*App.METERS_TO_UNITS,ForceMode.Acceleration);
            }
        }
        void LateUpdate() {
            if(room==null || !room.Playing || !visible || body==null) return;
            var delta=TrTransform.TR(transform.position,transform.rotation)*TrTransform.TR(initialPosition,initialRotation).inverse;
            foreach(var v in visuals) {
                var s=v.source;
                if(s.m_Type==Stroke.Type.BatchedBrushStroke) {
                    var target=v.canvasPose.inverse*delta*v.canvasPose;
                    if(!TrTransform.Approximately(v.applied,target) && s.TransformGeometryInPlace(target*v.applied.inverse,false)) v.applied=target;
                } else if(s.m_Object!=null && v.originalParent!=null) {
                    var t=s.m_Object.transform;
                    t.position=transform.position+transform.rotation*Quaternion.Inverse(initialRotation)*(v.originalParent.TransformPoint(v.localPosition)-initialPosition);
                    t.rotation=transform.rotation*Quaternion.Inverse(initialRotation)*v.originalParent.rotation*v.localRotation;
                }
            }
        }
        public void Restore() {
            foreach(var v in visuals) {
                var s=v.source;
                if(s.m_Type==Stroke.Type.BatchedBrushStroke && !TrTransform.Approximately(v.applied,TrTransform.identity))
                    s.TransformGeometryInPlace(v.applied.inverse,false);
                if(s.m_Object!=null && v.originalParent!=null) {
                    var t=s.m_Object.transform;
                    t.localPosition=v.localPosition;t.localRotation=v.localRotation;t.localScale=v.localScale;
                }
                if(v.hidden) {s.Hide(false);v.hidden=false;}
            }
            visuals.Clear(); gameObject.SetActive(false);
        }
        void OnTriggerEnter(Collider c) {
            var other=c.GetComponentInParent<EscapeRoomBody>();
            if(other!=null&&other!=this) {Fire(RoomEvent.Contact,other.data.id);other.Fire(RoomEvent.Contact,data.id);}
        }
        void OnCollisionEnter(Collision c) {
            var other=c.collider.GetComponentInParent<EscapeRoomBody>();
            if(other!=null&&other!=this) {Fire(RoomEvent.Contact,other.data.id);other.Fire(RoomEvent.Contact,data.id);}
        }
        public void Fire(RoomEvent trigger,string otherId) {
            if(room==null||!room.Playing) return;
            foreach(var rule in data.rules) {
                if(rule.when!=trigger || (trigger==RoomEvent.Contact && !string.IsNullOrEmpty(rule.otherId) && rule.otherId!=otherId) || (rule.once&&fired.Contains(rule))) continue;
                if(rule.once) fired.Add(rule); room.Enqueue(rule);
            }
        }
    }
}
