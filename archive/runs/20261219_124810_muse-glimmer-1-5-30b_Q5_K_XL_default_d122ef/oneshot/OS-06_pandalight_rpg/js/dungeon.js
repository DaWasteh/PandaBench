// Procedural dungeon generation — pure, seeded, deterministic
function generateDungeon(seed,floorNum){
  const rng=makeRng((seed>>>0)^Math.imul(floorNum+1,2654435761));
  const W=48,H=36;
  const tiles=new Array(W*H).fill(0); // 0 wall,1 floor,2 stairs,3 portal,4 spike,5 vent
  const rooms=[];let attempts=0;
  while(rooms.length<8&&attempts<200){attempts++;
    const rw=rng.int(6,11),rh=rng.int(5,8);
    const rx=rng.int(2,W-rw-3),ry=rng.int(2,H-rh-3);
    let overlap=false;
    for(const r of rooms){if(rx<r.x+r.w+2&&rx+rw+2>r.x&&ry<r.y+r.h+2&&ry+rh+2>r.y){overlap=true;break}}
    if(overlap)continue;
    rooms.push({x:rx,y:ry,w:rw,h:rh,cx:rx+(rw>>1),cy:ry+(rh>>1)});
  }
  // carve rooms
  for(const r of rooms)for(let y=r.y;y<r.y+r.h;y++)for(let x=r.x;x<r.x+r.w;x++)tiles[y*W+x]=1;
  // connect consecutive room centers with L corridors
  function carveH(x1,x2,y){for(let x=Math.min(x1,x2);x<=Math.max(x1,x2);x++)tiles[y*W+x]=1}
  function carveV(y1,y2,x){for(let y=Math.min(y1,y2);y<=Math.max(y1,y2);y++)tiles[y*W+x]=1}
  for(let i=1;i<rooms.length;i++){const a=rooms[i-1],b=rooms[i];if(rng.chance(0.5)){carveH(a.cx,b.cx,a.cy);carveV(a.cy,b.cy,b.cx)}else{carveV(a.cy,b.cy,a.cx);carveH(a.cx,b.cx,b.cy)}}
  // extra loop corridor
  if(rooms.length>3){const a=rooms[0],b=rooms[rooms.length-1];carveH(a.cx,b.cx,a.cy);carveV(a.cy,b.cy,b.cx)}
  const startRoom=rooms[0],exitRoom=rooms[rooms.length-1];
  const playerSpawn={x:startRoom.cx*32+16,y:startRoom.cy*32+16};
  const exit={x:exitRoom.cx*32+16,y:exitRoom.cy*32+16,tileX:exitRoom.cx,tileY:exitRoom.cy};
  tiles[exitRoom.cy*W+exitRoom.cx]=2; // stairs
  tiles[startRoom.cy*W+startRoom.cx]=3; // return portal
  // hazards
  const hazards=[];
  for(const r of rooms.slice(1)){if(rng.chance(0.45)){const hx=rng.int(r.x+1,r.x+r.w-2),hy=rng.int(r.y+1,r.y+r.h-2);if(tiles[hy*W+hx]===1){tiles[hy*W+hx]=rng.chance(0.5)?4:5;hazards.push({x:hx*32+16,y:hy*32+16,type:tiles[hy*W+hx]===4?'spike':'vent',phase:rng()*Math.PI*2})}}}
  // props: torches, crystals, rubble, chests, shrine
  const props=[];
  for(const r of rooms){const n=rng.int(2,5);for(let i=0;i<n;i++){const px=rng.int(r.x,r.x+r.w-1),py=rng.int(r.y,r.y+r.h-1);if(tiles[py*W+px]===1&&!(px===exitRoom.cx&&py===exitRoom.cy)&&!(px===startRoom.cx&&py===startRoom.cy)){props.push({x:px*32+16,y:py*32+16,type:rng.pick(['torch','crystal','rubble','barrel','bones']),phase:rng()*Math.PI*2})}}}
  const chests=[];
  const chestRooms=rooms.slice(1).sort(()=>rng()-0.5).slice(0,Math.min(2+Math.floor(floorNum/3),rooms.length-1));
  for(const r of chestRooms){const px=rng.int(r.x+1,r.x+r.w-2),py=rng.int(r.y+1,r.y+r.h-2);if(tiles[py*W+px]===1&&!(px===exitRoom.cx&&py===exitRoom.cy)){chests.push({x:px*32+16,y:py*32+16,opened:false,lootRolled:false})}}
  // enemies
  const enemies=[];
  const isBoss=floorNum%5===0;
  const types=isBoss?['chaser','skitter']:['chaser','spitter','skitter'];
  const count=Math.min(14+floorNum*2,34);
  for(let i=0;i<count;i++){const r=rooms[rng.int(1,rooms.length-1)];const px=rng.int(r.x+1,r.x+r.w-2),py=rng.int(r.y+1,r.y+r.h-2);if(tiles[py*W+px]===1&&dist(px*32+16,py*32+16,playerSpawn.x,playerSpawn.y)>110){const et=isBoss&&i===0?'boss':rng.pick(types);const elite=!isBoss&&rng.chance(0.08+floorNum*0.006);enemies.push({type:et,x:px*32+16,y:py*32+16,elite,seed:rng.int(0,999999)})}}
  if(isBoss&&!enemies.some(e=>e.type==='boss'))enemies.push({type:'boss',x:exitRoom.cx*32+16,y:(exitRoom.cy-1)*32+16,elite:false,seed:42});
  const explored=new Uint8Array(W*H);
  return {seed,floor:floorNum,width:W,height:H,tiles,rooms,startRoom,exitRoom,playerSpawn,exit,hazards,props,chests,enemies,explored,isBoss};
}
function isWalkable(dungeon,tx,ty){if(tx<0||ty<0||tx>=dungeon.width||ty>=dungeon.height)return false;const t=dungeon.tiles[ty*dungeon.width+tx];return t!==0}
function reachable(dungeon,fromX,fromY,toX,toY){
  const W=dungeon.width,H=dungeon.height;const seen=new Uint8Array(W*H);const q=[[fromX,fromY]];seen[fromY*W+fromX]=1;
  while(q.length){const [x,y]=q.pop();if(x===toX&&y===toY)return true;for(const [dx,dy] of [[1,0],[-1,0],[0,1],[0,-1]]){const nx=x+dx,ny=y+dy;if(nx>=0&&ny>=0&&nx<W&&ny<H&&!seen[ny*W+nx]&&isWalkable(dungeon,nx,ny)){seen[ny*W+nx]=1;q.push([nx,ny])}}}
  return false;
}
function dungeonSignature(dungeon){let s=dungeon.floor+':';for(let i=0;i<dungeon.tiles.length;i+=7)s+=dungeon.tiles[i]+',';return s}
if(typeof module!=='undefined')module.exports={generateDungeon,isWalkable,reachable,dungeonSignature};