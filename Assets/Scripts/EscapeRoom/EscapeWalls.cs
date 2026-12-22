using System;
using System.Collections.Generic;
using UnityEngine;
namespace TiltBrush.EscapeRoom {
    [Serializable] public sealed class EscapeWallData {
        public Vector3[] corners;
        public Color color=Color.gray;
        public float thickness;
    }
    internal sealed class EscapeWalls {
        readonly List<Vector3> points=new List<Vector3>(4);
        readonly List<GameObject> visuals=new List<GameObject>();
        readonly List<GameObject> markers=new List<GameObject>();
        GameObject root;
        Material material;
        Texture2D texture;
        bool playing;
        public bool Drawing {get;private set;}
        public int PointCount=>points.Count;
        void Ensure(){
            if(root!=null)return;
            root=new GameObject("Escape Brush - walls");
            var shader=Shader.Find("Universal Render Pipeline/Lit")??Shader.Find("Standard")??Shader.Find("Unlit/Texture");
            if(shader==null)shader=Shader.Find("Universal Render Pipeline/Unlit");
            material=new Material(shader);
            texture=new Texture2D(128,128,TextureFormat.RGBA32,true);
            texture.wrapMode=TextureWrapMode.Repeat;texture.filterMode=FilterMode.Bilinear;
            var pixels=new Color32[128*128];
            var rand=new System.Random(871);
            for(int y=0;y<128;y++)for(int x=0;x<128;x++){
                float grain=(float)rand.NextDouble()*.24f;
                float mottled=Mathf.PerlinNoise(x*.09f,y*.09f)*.18f;
                float groove=(y%32<2||(x+(y/32%2)*32)%64<2)?.19f:0;
                byte v=(byte)(Mathf.Clamp01(.68f+grain+mottled-groove)*255);
                pixels[y*128+x]=new Color32(v,v,v,255);
            }
            texture.SetPixels32(pixels);texture.Apply(true,false);
            if(material.HasProperty("_BaseMap"))material.SetTexture("_BaseMap",texture);
            if(material.HasProperty("_MainTex"))material.SetTexture("_MainTex",texture);
            if(material.HasProperty("_Smoothness"))material.SetFloat("_Smoothness",.12f);
            Sync();
        }
        public void Sync(){
            if(root==null)return;
            var p=App.Scene.Pose;
            root.transform.SetPositionAndRotation(p.translation,p.rotation);
            root.transform.localScale=Vector3.one*p.scale;
        }
        public void Begin(){Cancel();Ensure();Drawing=true;}
        public void Cancel(){
            Drawing=false;points.Clear();
            foreach(var m in markers)if(m!=null)UnityEngine.Object.Destroy(m);markers.Clear();
        }
        public void Clear(){
            Cancel();foreach(var v in visuals)DestroyWall(v);visuals.Clear();
        }
        public void Load(List<EscapeWallData> data){
            Clear();Ensure();
            foreach(var w in data)if(w!=null&&w.corners!=null&&w.corners.Length==4)Create(w);
        }
        public void SetPlaying(bool value){
            playing=value;
            foreach(var v in visuals)if(v!=null)v.GetComponent<MeshCollider>().enabled=value;
        }
        public string AddPoint(Vector3 world,Color color,List<EscapeWallData> list){
            if(!Drawing)return "Select Wall Brush";
            var pose=App.Scene.Pose;var p=pose.inverse*world;
            float min=.035f*App.METERS_TO_UNITS/Mathf.Max(.0001f,pose.scale);
            foreach(var existing in points)if(Vector3.Distance(existing,p)<min)return "Corners must be separated";
            if(points.Count>=4)return "Wall already closed";
            points.Add(p);
            if(points.Count==4){
                var a=points.ToArray();
                var n=Vector3.Cross(a[1]-a[0],a[2]-a[0]);
                if(n.magnitude<min*min){Cancel();return "Invalid wall: corners are collinear";}
                n.Normalize();
                // Fourth point is projected to the plane defined by first three.
                a[3]-=n*Vector3.Dot(a[3]-a[0],n);
                for(int i=0;i<4;i++){
                    var e=a[(i+1)%4]-a[i];var f=a[(i+2)%4]-a[(i+1)%4];
                    if(e.magnitude<min||Vector3.Dot(Vector3.Cross(e,f),n)<=min*min*.1f){Cancel();return "Invalid wall: use four convex corners in order";}
                }
                var w=new EscapeWallData{corners=a,color=color,thickness=.06f*App.METERS_TO_UNITS/Mathf.Max(.0001f,pose.scale)};
                Create(w);list.Add(w);Cancel();return "Wall created - 4 sides";
            }
            var marker=GameObject.CreatePrimitive(PrimitiveType.Sphere);
            marker.name="Wall corner "+points.Count;marker.transform.SetParent(root.transform,false);
            marker.transform.localPosition=p;marker.transform.localScale=Vector3.one*min;
            marker.GetComponent<Collider>().enabled=false;markers.Add(marker);
            return "Corner "+points.Count+"/4";
        }
        void Create(EscapeWallData w){
            Ensure();
            var a=w.corners;var n=Vector3.Cross(a[1]-a[0],a[2]-a[0]).normalized;
            if(n.sqrMagnitude<.5f)return;
            var v=new Vector3[8];var uv=new Vector2[8];
            var axis=(a[1]-a[0]).normalized;var up=Vector3.Cross(n,axis);
            for(int i=0;i<4;i++){
                v[i]=a[i]+n*w.thickness*.5f;v[i+4]=a[i]-n*w.thickness*.5f;
                uv[i]=uv[i+4]=new Vector2(Vector3.Dot(a[i]-a[0],axis),Vector3.Dot(a[i]-a[0],up))/Mathf.Max(w.thickness*4,.001f);
            }
            int[] tris={0,1,2,0,2,3,4,6,5,4,7,6,0,4,5,0,5,1,1,5,6,1,6,2,2,6,7,2,7,3,3,7,4,3,4,0};
            var mesh=new Mesh{name="Solid four-corner wall"};mesh.vertices=v;mesh.uv=uv;mesh.triangles=tris;mesh.RecalculateNormals();mesh.RecalculateBounds();
            var go=new GameObject("Four-corner wall");go.transform.SetParent(root.transform,false);
            go.AddComponent<MeshFilter>().sharedMesh=mesh;
            var r=go.AddComponent<MeshRenderer>();r.sharedMaterial=material;Paint(r,w.color);
            var c=go.AddComponent<MeshCollider>();c.sharedMesh=mesh;c.convex=true;c.enabled=playing;
            visuals.Add(go);
        }
        static void Paint(Renderer r,Color color){
            var b=new MaterialPropertyBlock();b.SetColor("_BaseColor",color);b.SetColor("_Color",color);r.SetPropertyBlock(b);
        }
        public void Recolor(List<EscapeWallData> list,Color color){
            if(list.Count==0||visuals.Count==0)return;
            list[list.Count-1].color=color;Paint(visuals[visuals.Count-1].GetComponent<Renderer>(),color);
        }
        public void DeleteLast(List<EscapeWallData> list){
            if(list.Count==0||visuals.Count==0)return;
            list.RemoveAt(list.Count-1);var v=visuals[visuals.Count-1];visuals.RemoveAt(visuals.Count-1);DestroyWall(v);
        }
        static void DestroyWall(GameObject v){
            if(v==null)return;v.SetActive(false);var mesh=v.GetComponent<MeshFilter>().sharedMesh;
            if(mesh!=null)UnityEngine.Object.Destroy(mesh);UnityEngine.Object.Destroy(v);
        }
    }
}
