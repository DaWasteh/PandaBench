// Seeded RNG - mulberry32
function mulberry32(seed){let a=seed>>>0;return function(){a|=0;a=a+0x6D2B79F5|0;let t=Math.imul(a^a>>>15,1|a);t=t+Math.imul(t^t>>>7,61|t)^t;return((t^t>>>14)>>>0)/4294967296}}
function hashSeed(str){let h=2166136261>>>0;for(let i=0;i<str.length;i++){h^=str.charCodeAt(i);h=Math.imul(h,16777619)}return h>>>0}
function makeRng(seed){const r=mulberry32(seed>>>0);r.int=(min,max)=>Math.floor(r()*(max-min+1))+min;r.pick=arr=>arr[Math.floor(r()*arr.length)];r.chance=p=>r()<p;r.range=(min,max)=>min+r()*(max-min);return r}
function clamp(v,a,b){return Math.max(a,Math.min(b,v))}
function dist(x1,y1,x2,y2){return Math.hypot(x2-x1,y2-y1)}
function angleTo(x1,y1,x2,y2){return Math.atan2(y2-y1,x2-x1)}
function lerp(a,b,t){return a+(b-a)*t}
if(typeof module!=='undefined')module.exports={mulberry32,hashSeed,makeRng,clamp,dist,angleTo,lerp};