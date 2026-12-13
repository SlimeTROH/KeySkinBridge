using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace KeySkin
{
    // Non-executing reader for SkinFile. Submessages are views of the original
    // buffer. This also handles packed lists and preserves repeated module order.
    internal sealed class VMsg
    {
        sealed class Field
        {
            public int Wire,Offset,Length;
            public ulong Integer;
            public VMsg Child;
        }
        sealed class Budget { public int Remaining=850000; }
        readonly Dictionary<int,List<Field>> fields=new Dictionary<int,List<Field>>();
        static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
        static readonly VMsg Empty=new VMsg();
        readonly byte[] data;
        readonly Budget budget;
        readonly int depth;
        VMsg() {}
        public VMsg(byte[] data):this(data,0,data.Length,0,new Budget()) {}
        internal VMsg(byte[] data,int offset,int length):this(data,offset,length,0,new Budget()) {}
        static InvalidDataException Bad() => new InvalidDataException("info.asm 的 Protobuf 数据损坏或不完整。");
        static ulong Var(byte[] bytes,ref int pos,int end)
        {
            ulong result=0;
            for(int shift=0;shift<64;shift+=7)
            {
                if(pos>=end) throw Bad();
                byte b=bytes[pos++];
                if(shift==63 && b>1) throw Bad();
                result|=(ulong)(b&127)<<shift;
                if(b<128) return result;
            }
            throw Bad();
        }
        VMsg(byte[] bytes,int pos,int length,int level,Budget max)
        {
            data=bytes;budget=max;depth=level;
            if(level>24 || pos<0 || length<0 || pos>bytes.Length-length) throw Bad();
            int end=pos+length;
            while(pos<end)
            {
                ulong tag=Var(bytes,ref pos,end);
                if(tag<8 || tag>uint.MaxValue || --budget.Remaining<0) throw Bad();
                int id=(int)(tag>>3);
                var f=new Field { Wire=(int)(tag&7) };
                switch(f.Wire)
                {
                    case 0: f.Integer=Var(bytes,ref pos,end); break;
                    case 1: f.Length=8; break;
                    case 2:
                        ulong size=Var(bytes,ref pos,end);
                        if(size>(ulong)(end-pos)) throw Bad();
                        f.Length=(int)size;break;
                    case 5: f.Length=4;break;
                    default: throw Bad();
                }
                if(f.Length>end-pos) throw Bad();
                f.Offset=pos;pos+=f.Length;
                if(!fields.TryGetValue(id,out var list)) fields.Add(id,list=new List<Field>());
                list.Add(f);
            }
        }
        Field Last(int field)=> fields.TryGetValue(field,out var list)?list[list.Count-1]:null;
        public bool Has(int field)=>fields.ContainsKey(field);
        public int I(int field,int fallback=0)
        {
            var f=Last(field);
            if(f==null) return fallback;
            if(f.Wire==0) return unchecked((int)f.Integer);
            return checked((int)N(field,fallback));
        }
        public double N(int field,double fallback=0)
        {
            var f=Last(field);
            if(f==null) return fallback;
            double n;
            switch(f.Wire)
            {
                case 0:n=unchecked((long)f.Integer);break;
                case 1:n=BitConverter.ToDouble(data,f.Offset);break;
                case 5:n=BitConverter.ToSingle(data,f.Offset);break;
                default:return fallback;
            }
            if(double.IsNaN(n)||double.IsInfinity(n)) throw Bad();
            return n;
        }
        public string S(int field,string fallback="")
        {
            var f=Last(field);
            if(f==null||f.Wire!=2) return fallback;
            if(f.Length>1048576) throw Bad();
            return Utf8.GetString(data,f.Offset,f.Length);
        }
        VMsg Child(Field f)
        {
            if(f==null) return Empty;
            if(f.Wire!=2) throw Bad();
            return f.Child??(f.Child=new VMsg(data,f.Offset,f.Length,depth+1,budget));
        }
        public VMsg M(int field)=>Child(Last(field));
        public IEnumerable<VMsg> All(int field)
        {
            return fields.TryGetValue(field,out var list)?list.Select(Child):Enumerable.Empty<VMsg>();
        }
        public IEnumerable<int> Ints(int field)
        {
            List<Field> list;
            if(!fields.TryGetValue(field,out list)) yield break;
            foreach(var f in list)
            {
                if(f.Wire==0) yield return unchecked((int)f.Integer);
                else if(f.Wire==2)
                {
                    int pos=f.Offset,end=f.Offset+f.Length;
                    while(pos<end) yield return unchecked((int)Var(data,ref pos,end));
                }
            }
        }
    }
}
