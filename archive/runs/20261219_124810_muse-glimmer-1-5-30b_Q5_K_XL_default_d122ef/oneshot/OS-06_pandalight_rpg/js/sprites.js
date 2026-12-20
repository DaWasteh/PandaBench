// Procedural pixel-art sprites drawn to offscreen canvases
function makeCanvas(w,h){const c=document.createElement('canvas');c.width=w;c.height=h;return c}
function drawPixels(ctx,map,palette,scale){
  scale=scale||1;
  for(let y=0;y<map.length;y++)for(let x=0;x<map[y].length;x++){const ch=map[y][x];if(palette[ch]){ctx.fillStyle=palette[ch];ctx.fillRect(x*scale,y*scale,scale,scale)}}
}
function buildSprite(map,palette,scale){const c=makeCanvas(map[0].length*scale,map.length*scale);drawPixels(c.getContext('2d'),map,palette,scale);return c}
const SPRITES={};
function initSprites(){
  const heroMap=["....KKKK....","...KHHHHK...","..KHHHHHHK..","..KHEHHHEK..","..KHHHHHHK..","...KHHHHK...","....KTTK....","..KKTTTTKK..",".KSSKTTKSSK.",".KSSKTTKSSK.","..K.K..K.K..","..K.K..K.K..","..KK...KK..."];
  SPRITES.hero=buildSprite(heroMap,{K:'#1a1208',H:'#e8b88a',E:'#222',T:'#3a6ac8',S:'#5a3a1a'},2);
  const houndMap=["....KKKK....","..KKHHHHKK..",".KHHHHHHHHK.",".KHEHHHHHEK.",".KHHHHHHHHK.","..KKHHHHKK..",".K..K..K..K.","..K....K....","...K..K.....","..K..K..K..."];
  SPRITES.hound=buildSprite(houndMap,{K:'#1a0a0a',H:'#c0392b',E:'#ffe95a'},2);
  const spitterMap=["....KKKK....","..KKGGGGKK..",".KGGGGGGGGK.",".KGWGGGGWGK.",".KGGGGGGGGK.","..KKGGGGKK..","...K.GG.K...","..K..GG..K..",".K...GG...K."];
  SPRITES.spitter=buildSprite(spitterMap,{K:'#0a1a0a',G:'#27ae60',W:'#fff'},2);
  const skitterMap=["..K..K..K...",".K..K..K.K..","..KKKKKKK...",".KPPPPPPP K.",".KPEPPPPEP K",".KPPPPPPPPK.","..KPPPPPK...",".K.K...K.K..","..K.K.K.....",".K..K..K...."];
  SPRITES.skitter=buildSprite(skitterMap,{K:'#140a1a',P:'#8e44ad',E:'#ff5555'},2);
  const bossMap=["...KKKKKK...","..KRRRRRRK..",".KRRRRRRRRK.",".KREWRRWERK.",".KRRRRRRRRK.","..KRRRRRRK..",".KRRRRRRRRK.","..KKKKKKKK..","...K.K.K....","..K.K.K.K..."];
  SPRITES.boss=buildSprite(bossMap,{K:'#1a0a00',R:'#e67e22',E:'#ff2222',W:'#fff'},3);
  const npcMap=["....KKKK....","...KFFFFK...","..KFFFFFFK..","..KFEFFEFK..","..KFFFFFFK..","...KFFFFK...","....KCCK....","..KKCCCCKK..",".KRRKCCKRRK.",".KRRKCCKRRK.","..K.K..K.K..","..K.K..K.K.."];
  SPRITES.npc=buildSprite(npcMap,{K:'#1a1208',F:'#e8b88a',E:'#222',C:'#7a4a9e',R:'#4a6a3a'},2);
  const merchantMap=["....KKKK....","...KFFFFK...","..KFFFFFFK..","..KFEFFEFK..","..KFFFFFFK..","...KFFFFK...","....KAAK....","..KKAAAAKK..",".KSSKAAKSSK.",".KSSKAAKSSK.","..K.K..K.K..","..K.K..K.K.."];
  SPRITES.merchant=buildSprite(merchantMap,{K:'#1a1208',F:'#d8a070',E:'#222',A:'#c8a02a',S:'#6a4a2a'},2);
  const elderMap=["....KKKK....","...KFFFFK...","..KFFFFFFK..","..KFEFFEFK..","..KFFFFFFK..","...KFFFFK...","....KWWK....","..KKWWWWKK..",".KBBKWWKBBK.",".KBBKWWKBBK.","..K.K..K.K..","..K.K..K.K.."];
  SPRITES.elder=buildSprite(elderMap,{K:'#1a1208',F:'#e8c8a8',E:'#222',W:'#ddd',B:'#3a3a5a'},2);
}
if(typeof window!=='undefined')window.addEventListener('DOMContentLoaded',()=>{if(typeof initSprites==='function')initSprites()});
if(typeof module!=='undefined')module.exports={initSprites,buildSprite};