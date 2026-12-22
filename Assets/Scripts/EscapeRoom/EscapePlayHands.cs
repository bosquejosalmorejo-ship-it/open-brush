using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.Hands;

namespace TiltBrush.EscapeRoom {
    // Separate kinematic bodies for individual joints, using real XR Hands poses.
    internal sealed class EscapePlayHands {
        static readonly XRHandJointID[] joints={
            XRHandJointID.Palm,XRHandJointID.ThumbProximal,XRHandJointID.ThumbDistal,XRHandJointID.ThumbTip,
            XRHandJointID.IndexProximal,XRHandJointID.IndexIntermediate,XRHandJointID.IndexDistal,XRHandJointID.IndexTip,
            XRHandJointID.MiddleProximal,XRHandJointID.MiddleIntermediate,XRHandJointID.MiddleDistal,XRHandJointID.MiddleTip,
            XRHandJointID.RingProximal,XRHandJointID.RingIntermediate,XRHandJointID.RingDistal,XRHandJointID.RingTip,
            XRHandJointID.LittleProximal,XRHandJointID.LittleIntermediate,XRHandJointID.LittleDistal,XRHandJointID.LittleTip
        };
        static readonly int[] tips={3,7,11,15,19};
        sealed class Hand {
            public Transform anchor;
            public Rigidbody[] rigid=new Rigidbody[joints.Length];
            public SphereCollider[] colliders=new SphereCollider[joints.Length];
            public Pose[] poses=new Pose[joints.Length];
            public bool[] valid=new bool[joints.Length];
            public bool tracked,closed,wasClosed,armed;
            public EscapeRoomBody held;
            public HashSet<EscapeRoomBody> contacts=new HashSet<EscapeRoomBody>(), next=new HashSet<EscapeRoomBody>();
        }
        readonly Hand[] hands={new Hand(),new Hand()};
        readonly Collider[] overlap=new Collider[64];
        GameObject root;
        public int TrackedCount => (hands[0].tracked?1:0)+(hands[1].tracked?1:0);
        public bool AllOpen => TrackedCount>0&&(!hands[0].tracked||!hands[0].closed)&&(!hands[1].tracked||!hands[1].closed);
        public void Start(){
            Stop();root=new GameObject("Escape Brush - physical hands");
            var created=new List<Collider>();
            for(int h=0;h<2;h++){
                var hand=hands[h];hand.anchor=new GameObject(h==0?"Left grab":"Right grab").transform;
                hand.anchor.SetParent(root.transform,false);
                for(int i=0;i<joints.Length;i++){
                    var go=new GameObject((h==0?"L ":"R ")+joints[i]);go.transform.SetParent(root.transform,false);
                    var rb=go.AddComponent<Rigidbody>();rb.isKinematic=true;rb.useGravity=false;rb.collisionDetectionMode=CollisionDetectionMode.ContinuousSpeculative;
                    var c=go.AddComponent<SphereCollider>();c.radius=(i==0?.028f:.009f)*App.METERS_TO_UNITS;c.enabled=false;
                    foreach(var other in created)Physics.IgnoreCollision(other,c,true);
                    created.Add(c);hand.rigid[i]=rb;hand.colliders[i]=c;
                }
            }
        }
        public void Stop(){
            foreach(var h in hands){
                Release(h,false);h.tracked=h.closed=h.wasClosed=h.armed=false;h.contacts.Clear();h.next.Clear();
                for(int i=0;i<joints.Length;i++){h.valid[i]=false;if(h.colliders[i]!=null)h.colliders[i].enabled=false;}
            }
            if(root!=null){root.SetActive(false);Object.Destroy(root);root=null;}
        }
        public bool TryTip(int hand,out Vector3 tip){tip=hands[hand].poses[7].position;return hands[hand].tracked&&hands[hand].valid[7];}
        public void Sample(){
            if(root==null)return;
            for(int s=0;s<2;s++){
                var h=hands[s];
                for(int i=0;i<joints.Length;i++)h.valid[i]=AndroidXRHandBridge.TryEscapeJoint(s==1,joints[i],out h.poses[i]);
                h.tracked=h.valid[0]&&h.valid[3]&&h.valid[7];
                if(!h.tracked){
                    Release(h,false);h.closed=h.wasClosed=h.armed=false;h.contacts.Clear();continue;
                }
                float u=App.METERS_TO_UNITS;
                float pinch=Vector3.Distance(h.poses[3].position,h.poses[7].position)/u;
                int curled=0;
                for(int f=1;f<tips.Length;f++){
                    int i=tips[f];if(h.valid[i]&&Vector3.Distance(h.poses[i].position,h.poses[0].position)<(h.closed?.09f:.065f)*u)curled++;
                }
                bool fist=curled>=3;
                h.closed=pinch<(h.closed?.037f:.024f)||fist;
                Vector3 center=fist?h.poses[0].position:(h.poses[3].position+h.poses[7].position)*.5f;
                h.anchor.SetPositionAndRotation(center,h.poses[0].rotation);
            }
        }
        public void MoveColliders(){
            if(root==null)return;
            foreach(var h in hands)for(int i=0;i<joints.Length;i++){
                var c=h.colliders[i];var rb=h.rigid[i];
                bool enable=h.tracked&&h.valid[i];
                if(!enable){c.enabled=false;continue;}
                var p=h.poses[i];
                if(!c.enabled||Vector3.Distance(rb.position,p.position)>.18f*App.METERS_TO_UNITS){
                    c.enabled=false;rb.position=p.position;rb.rotation=p.rotation;c.enabled=true;
                }else{rb.MovePosition(p.position);rb.MoveRotation(p.rotation);}
            }
        }
        void Release(Hand h,bool velocity){
            if(h.held==null)return;
            foreach(var c in h.colliders)if(c!=null)h.held.IgnoreHand(c,false);
            h.held.Release(velocity);h.held=null;
        }
        public void Interact(List<EscapeRoomBody> bodies,bool enabled){
            foreach(var h in hands){
                if(!h.tracked)continue;
                if(!h.closed)h.armed=true;
                if(!enabled){h.wasClosed=h.closed;continue;}
                if(h.held!=null&&(!h.held.visible||!h.closed))Release(h,h.held.visible);
                if(h.armed&&h.closed&&!h.wasClosed){
                    EscapeRoomBody candidate=null;float best=.055f*App.METERS_TO_UNITS;
                    foreach(var b in bodies){
                        if(b==null||!b.visible||!b.data.grabbable||b.held)continue;
                        float d=b.DistanceTo(h.anchor.position);
                        foreach(int i in tips)if(h.valid[i])d=Mathf.Min(d,b.DistanceTo(h.poses[i].position));
                        if(d<best){best=d;candidate=b;}
                    }
                    if(candidate!=null){candidate.BeginGrab(h.anchor);if(candidate.held){h.held=candidate;foreach(var c in h.colliders)candidate.IgnoreHand(c,true);}}
                }
                h.wasClosed=h.closed;
                h.next.Clear();
                foreach(int i in tips){
                    if(!h.valid[i])continue;
                    int count=Physics.OverlapSphereNonAlloc(h.poses[i].position,.014f*App.METERS_TO_UNITS,overlap,~0,QueryTriggerInteraction.Collide);
                    for(int j=0;j<count;j++){
                        var b=overlap[j].GetComponentInParent<EscapeRoomBody>();
                        if(b!=null&&b.visible&&b!=h.held)h.next.Add(b);
                    }
                }
                foreach(var b in h.next)if(!h.contacts.Contains(b)){
                    b.Fire(RoomEvent.Press,null);b.Fire(RoomEvent.Contact,null);
                }
                h.contacts.Clear();h.contacts.UnionWith(h.next);
            }
        }
    }
}
