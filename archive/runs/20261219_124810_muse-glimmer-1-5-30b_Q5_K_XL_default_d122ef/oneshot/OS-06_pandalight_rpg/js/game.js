// Core game state, loop, combat, AI, rendering
const TILE=32;
const Game={
  state:'title', // title, playing, paused, dead
  save:null, player:null, camera:{x:0,y:0}, keys:{}, mouse:{x:640,y:360,down:false,rdown:false,wx:0,wy:0},
  world:null, // {type:'town'|'dungeon', dungeon, w,h, npcs, props, bounds}
  enemies:[], projectiles:[], particles:[], pickups:[], dmgNumbers:[], lights:[],
  time:0, shake:0, attackCd:0, castCd:0, dashCd:0, dashTime:0, dashDir:{x:1,y:0}, iframes:0,
  swingAnim:0, swingAngle:0, hurtFlash:0, selectedInv:-1, mapOpen:false, lastInteract:null,
  townProps:[], startTime:0,
  newGame(){
    this.save=defaultSave();
    this.save.inventory=[generateItem(makeRng(Date.now()%100000),1,'weapon'),generateItem(makeRng(Date.now()%100000+7),1,'armor')];
    this.save.equipment.weapon=this.save.inventory[0];this.save.inventory.shift();
    this.save.equipment.armor=this.save.inventory[0];this.save.inventory.shift();
    this.save.quest=generateQuest(makeRng(this.save.seed),1,0);
    this.save.shopStock=this.generateShopStock();
    this.save.merchantRefreshKey='lv1_run0';
    writeSave(this.save);
    this.enterTown(true);
  },
  continueGame(){
    const s=loadSave();if(!s)return false;
    this.save=s;
    AudioSys.muted=!!s.settings.muted;AudioSys.volume=s.settings.volume||0.7;
    this.enterTown(false);
    return true;
  },
  generateShopStock(){
    const rng=makeRng(this.save.seed*31+this.save.level*101+Date.now()%997);
    const stock=[];for(let i=0;i<6;i++)stock.push(generateItem(rng,this.save.level));
    stock.push(makePotion());stock.push(makePotion());
    return stock;
  },
  refreshShopIfNeeded(){
    const key='lv'+this.save.level+'_run'+(this.save.highestDepth||0);
    if(this.save.merchantRefreshKey!==key){this.save.shopStock=this.generateShopStock();this.save.merchantRefreshKey=key;writeSave(this.save)}
  },
  enterTown(first){
    this.state='playing';this.world={type:'town',w:640,h:480};
    this.enemies=[];this.projectiles=[];this.particles=[];this.pickups=[];this.dmgNumbers=[];
    this.player={x:320,y:360,vx:0,vy:0,radius:14,dirX:0,dirY:1,walkPhase:0,moving:false,hp:this.maxHp(),mp:this.maxMp()};
    this.townProps=[
      {id:'elder',x:180,y:150,type:'elder',name:'Elder Maren',sprite:'elder',interact:'quest'},
      {id:'merchant',x:460,y:150,type:'merchant',name:'Mira the Merchant',sprite:'merchant',interact:'merchant'},
      {id:'chest',x:320,y:120,type:'chest',name:'Storage Chest',sprite:null,interact:'chest'},
      {id:'portal',x:320,y:70,type:'portal',name:'Dungeon Portal',sprite:null,interact:'portal'},
      {id:'npc1',x:120,y:280,type:'npc',name:'Bram the Blacksmith',sprite:'npc',interact:'talk'},
      {id:'npc2',x:520,y:280,type:'npc',name:'Wren the Herbalist',sprite:'npc',interact:'talk'},
      {id:'npc3',x:250,y:400,type:'npc',name:'Old Tam',sprite:'npc',interact:'talk'}
    ];
    this.save.currentFloor=0;this.persist();
    if(first)UI.toast('Welcome to Emberford! Talk to Elder Maren (E).');
    UI.updateAll();
  },
  enterDungeon(floor){
    const d=generateDungeon(this.save.seed,floor);
    // Guarantee reachability: regenerate with seed offset if needed (should rarely happen)
    let tries=0;
    while(!reachable(d,Math.floor(d.playerSpawn.x/32),Math.floor(d.playerSpawn.y/32),d.exit.tileX,d.exit.tileY)&&tries<5){tries++;const nd=generateDungeon(this.save.seed+ tries*7919, floor);Object.assign(d,nd)}
    this.world={type:'dungeon',dungeon:d,w:d.width*TILE,h:d.height*TILE};
    this.enemies=d.enemies.map(e=>this.spawnEnemy(e.type,e.x,e.y,e.elite));
    this.projectiles=[];this.particles=[];this.pickups=[];this.dmgNumbers=[];
    this.player={x:d.playerSpawn.x,y:d.playerSpawn.y,vx:0,vy:0,radius:14,dirX:0,dirY:1,walkPhase:0,moving:false,hp:this.player?Math.max(20,this.player.hp):this.maxHp(),mp:this.maxMp()};
    this.save.currentFloor=floor;
    if(floor>this.save.highestDepth)this.save.highestDepth=floor;
    this.persist();UI.updateAll();
    if(d.isBoss){AudioSys.play('boss');UI.toast('⚠ A Guardian stirs on this floor...')}
    else UI.toast('Floor '+floor+' — find the stairs ⬇');
  },
  spawnEnemy(type,x,y,elite){
    const def=ENEMY_DEFS[type];const floor=this.save.currentFloor||1;const sc=scaleEnemy(def,floor,!!elite);
    return {type,x,y,vx:0,vy:0,radius:def.radius,elite:!!elite,hp:sc.hp,maxHp:sc.hp,dmg:sc.dmg,speed:sc.speed,xp:sc.xp,goldMin:sc.goldMin,goldMax:sc.goldMax,behavior:def.behavior,attackCd:0,hitFlash:0,walkPhase:Math.random()*6,state:'idle',targetX:x,targetY:y,shootCd:1+Math.random()*1.5,chargeCd:2+Math.random()*2,charging:0,dead:false,aggro:false};
  },
  maxHp(){return 90+this.save.level*14+(this.derived().vit||0)*3}
  ,maxMp(){return 40+this.save.level*6+(this.derived().int||0)*2},
  derived(){
    const s=this.save;const d={str:5+(s.level-1)*2,agi:5+(s.level-1),int:5+(s.level-1)*2,vit:5+(s.level-1)};
    for(const k of ['weapon','armor','accessory']){const it=s.equipment[k];if(it&&it.stats){if(it.stats.strBonus)d.str+=it.stats.strBonus;if(it.stats.agiBonus)d.agi+=it.stats.agiBonus;if(it.stats.intBonus)d.int+=it.stats.intBonus;if(it.stats.vitBonus)d.vit+=it.stats.vitBonus}}
    return d;
  },
  weaponDamage(){const w=this.save.equipment.weapon;const base=w?w.stats.damage:6;return base+this.derived().str},
  armorDefense(){const a=this.save.equipment.armor;return a?a.stats.defense:0},
  persist(){this.save.lastPlayed=Date.now();writeSave(this.save)},
  saveNow(){this.persist();UI.toast('💾 Saved!')},
  // ---------- input helpers ----------
  isWallAt(px,py){
    if(this.world.type==='town')return px<24||py<24||px>this.world.w-24||py>this.world.h-24;
    const tx=Math.floor(px/TILE),ty=Math.floor(py/TILE);
    if(tx<0||ty<0||tx>=this.world.dungeon.width||ty>=this.world.dungeon.height)return true;
    return this.world.dungeon.tiles[ty*this.world.dungeon.width+tx]===0;
  },
  collideMove(ent,dx,dy){
    // axis separated collision against walls
    if(!this.isWallAt(ent.x+dx+Math.sign(dx)*ent.radius*0.7,ent.y))ent.x+=dx;
    if(!this.isWallAt(ent.x,ent.y+dy+Math.sign(dy)*ent.radius*0.7))ent.y+=dy;
    // keep inside world
    ent.x=clamp(ent.x,20,this.world.w-20);ent.y=clamp(ent.y,20,this.world.h-20);
  },
  // ---------- combat ----------
  primaryAttack(){
    if(this.attackCd>0||this.state!=='playing')return;
    this.attackCd=0.32;this.swingAnim=0.18;this.swingAngle=Math.atan2(this.mouse.wy-this.player.y,this.mouse.wx-this.player.x);
    AudioSys.play('swing');
    const range=52,arc=1.3;
    for(const e of this.enemies){if(e.dead)continue;const d=dist(this.player.x,this.player.y,e.x,e.y);if(d<range+e.radius){let ang=Math.atan2(e.y-this.player.y,e.x-this.player.x);let diff=Math.abs(((ang-this.swingAngle+Math.PI*3)%(Math.PI*2))-Math.PI);if(diff<arc||d<34){this.damageEnemy(e,this.weaponDamage(),ang)}}}
  },
  castFirebolt(){
    if(this.castCd>0||this.state!=='playing')return;
    const cost=8;if(this.player.mp<cost){UI.toast('Not enough mana!');AudioSys.play('error');return}
    this.player.mp-=cost;this.castCd=0.45;
    const ang=Math.atan2(this.mouse.wy-this.player.y,this.mouse.wx-this.player.x);
    this.projectiles.push({x:this.player.x+Math.cos(ang)*18,y:this.player.y+Math.sin(ang)*18,vx:Math.cos(ang)*420,vy:Math.sin(ang)*420,radius:7,fromPlayer:true,damage:14+this.derived().int*1.2+this.derived().str*0.3,life:1.2,kind:'fire'});
    AudioSys.play('fire');
    this.spawnParticles(this.player.x+Math.cos(ang)*18,this.player.y+Math.sin(ang)*18,6,'#ff7b00');
  },
  damageEnemy(e,dmg,ang){
    if(e.dead)return;
    const crit=Math.random()<0.12;if(crit)dmg=Math.round(dmg*1.7);
    e.hp-=dmg;e.hitFlash=0.12;e.aggro=true;
    e.x+=Math.cos(ang)*8;e.y+=Math.sin(ang)*8;
    this.spawnDmg(e.x,e.y-20,Math.round(dmg),crit?'#ffe95a':'#fff',crit?20:14);
    this.spawnParticles(e.x,e.y,crit?10:6,'#ff5555');
    AudioSys.play('hit');this.shake=Math.min(6,this.shake+2);
    if(e.hp<=0)this.killEnemy(e);
  },
  killEnemy(e){
    e.dead=true;AudioSys.play('death');
    this.spawnParticles(e.x,e.y,16,'#c0392b');this.spawnParticles(e.x,e.y,8,'#ffcc33');
    this.gainXp(e.xp);
    const gold=Math.floor(Math.random()*(e.goldMax-e.goldMin+1))+e.goldMin;
    this.save.gold+=gold;this.spawnDmg(e.x,e.y-34,'+'+gold+' 🪙','#ffd75a',13);
    // drops
    const roll=Math.random();
    if(roll<0.18)this.pickups.push({x:e.x,y:e.y,kind:'potion',item:makePotion(),bob:Math.random()*6});
    else if(roll<0.42){const rng=makeRng(Date.now()%99991+e.x|0);this.pickups.push({x:e.x,y:e.y,kind:'item',item:generateItem(rng,Math.max(1,this.save.level+Math.floor((this.save.currentFloor-1)/2))),bob:Math.random()*6})}
    else if(roll<0.5&&this.save.quest&&this.save.quest.kind==='collect')this.pickups.push({x:e.x,y:e.y,kind:'quest',questItemId:this.save.quest.questItemId,bob:Math.random()*6});
    if(this.save.quest&&this.save.quest.kind==='kill'&&this.save.quest.enemyType===e.type&&!this.save.quest.complete){this.save.quest.progress=Math.min(this.save.quest.target,this.save.quest.progress+1);UI.updateQuest()}
    this.persist();
  },
  gainXp(amount){
    this.save.xp+=amount;
    while(this.save.xp>=xpForLevel(this.save.level)){this.save.xp-=xpForLevel(this.save.level);this.save.level++;this.player.hp=this.maxHp();this.player.mp=this.maxMp();AudioSys.play('levelup');UI.toast('⭐ LEVEL UP! You are now level '+this.save.level);this.spawnParticles(this.player.x,this.player.y,24,'#ffe95a');this.refreshShopIfNeeded()}
    UI.updateAll();
  },
  hurtPlayer(dmg,srcX,srcY){
    if(this.iframes>0||this.dashTime>0||this.state!=='playing')return;
    const def=this.armorDefense();const taken=Math.max(1,Math.round(dmg-def*0.6));
    this.player.hp-=taken;this.iframes=0.5;this.hurtFlash=0.25;
    document.getElementById('damageVignette').style.opacity=1;setTimeout(()=>document.getElementById('damageVignette').style.opacity=0,220);
    const ang=Math.atan2(this.player.y-srcY,this.player.x-srcX);this.player.x+=Math.cos(ang)*10;this.player.y+=Math.sin(ang)*10;
    this.spawnDmg(this.player.x,this.player.y-22,'-'+taken,'#ff6666',16);
    this.spawnParticles(this.player.x,this.player.y,8,'#ff3333');
    AudioSys.play('hurt');this.shake=Math.min(8,this.shake+4);
    UI.updateAll();
    if(this.player.hp<=0){this.player.hp=0;this.die()}
  },
  die(){
    this.state='dead';this.save.currentFloor=0;this.persist();
    document.getElementById('deathText').textContent='You fell on floor '+Math.max(1,this.save.currentFloor||1)+' — but Emberford keeps your gold and gear.';
    document.getElementById('deathScreen').classList.add('open');
  },
  respawn(){document.getElementById('deathScreen').classList.remove('open');this.player.hp=this.maxHp();this.player.mp=this.maxMp();this.enterTown(false)},
  usePotion(){
    if(this.save.potions<=0){UI.toast('No potions! (Q)');AudioSys.play('error');return}
    if(this.player.hp>=this.maxHp()){UI.toast('HP already full');return}
    this.save.potions--;this.player.hp=Math.min(this.maxHp(),this.player.hp+45);AudioSys.play('potion');this.spawnParticles(this.player.x,this.player.y,10,'#ff6b8a');UI.updateAll();this.persist();
  },
  dash(){
    if(this.dashCd>0||this.state!=='playing')return;
    const dx=this.player.dirX,dy=this.player.dirY;const len=Math.hypot(dx,dy)||1;
    this.dashDir={x:dx/len,y:dy/len};this.dashTime=0.18;this.dashCd=0.9;this.iframes=Math.max(this.iframes,0.25);
    AudioSys.play('dash');this.spawnParticles(this.player.x,this.player.y,8,'#6ec6ff');
  },
  // ---------- fx ----------
  spawnParticles(x,y,n,color){for(let i=0;i<n&&this.particles.length<400;i++){const a=Math.random()*Math.PI*2,s=40+Math.random()*140;this.particles.push({x,y,vx:Math.cos(a)*s,vy:Math.sin(a)*s-30,life:0.4+Math.random()*0.4,maxLife:0.8,color,size:2+Math.random()*3})}},
  spawnDmg(x,y,text,color,size){if(this.dmgNumbers.length>60)this.dmgNumbers.shift();this.dmgNumbers.push({x,y,text:String(text),color:color||'#fff',size:size||14,life:0.9,vy:-42})},
  // ---------- update ----------
  update(dt){
    if(this.state!=='playing')return;
    this.time+=dt;
    this.attackCd=Math.max(0,this.attackCd-dt);this.castCd=Math.max(0,this.castCd-dt);this.dashCd=Math.max(0,this.dashCd-dt);this.iframes=Math.max(0,this.iframes-dt);this.swingAnim=Math.max(0,this.swingAnim-dt);this.hurtFlash=Math.max(0,this.hurtFlash-dt);this.shake=Math.max(0,this.shake-dt*22);
    if(this.dashTime>0){this.dashTime-=dt;this.player.x+=this.dashDir.x*380*dt;this.player.y+=this.dashDir.y*380*dt;this.player.x=clamp(this.player.x,20,this.world.w-20);this.player.y=clamp(this.player.y,20,this.world.h-20)}
    // movement
    let mx=(this.keys['KeyD']?1:0)-(this.keys['KeyA']?1:0),my=(this.keys['KeyS']?1:0)-(this.keys['KeyW']?1:0);
    if(mx||my){const l=Math.hypot(mx,my);mx/=l;my/=l;this.player.dirX=mx;this.player.dirY=my;this.player.moving=true;this.player.walkPhase+=dt*11;const sp=210+this.derived().agi*1.2;if(this.dashTime<=0)this.collideMove(this.player,mx*sp*dt,my*sp*dt)}
    else this.player.moving=false;
    // regen small
    this.player.mp=Math.min(this.maxMp(),this.player.mp+dt*3);
    // mouse world
    const cv=document.getElementById('game');const rect=cv.getBoundingClientRect();const scaleX=cv.width/rect.width,scaleY=cv.height/rect.height;
    this.mouse.wx=(this.mouse.x*scaleX)+this.camera.x;this.mouse.wy=(this.mouse.y*scaleY)+this.camera.y;
    // hazards
    if(this.world.type==='dungeon'){for(const h of this.world.dungeon.hazards){h.phase+=dt;const d=dist(this.player.x,this.player.y,h.x,h.y);if(d<18){if(h.type==='spike'&&Math.sin(h.phase*2.4)>0.4)this.hurtPlayer(7,h.x,h.y);else if(h.type==='vent'&&Math.sin(h.phase*1.6)>0.55)this.hurtPlayer(8,h.x,h.y)}}}
    // enemies
    for(const e of this.enemies){if(e.dead)continue;this.updateEnemy(e,dt)}
    this.enemies=this.enemies.filter(e=>!e.dead);
    // projectiles
    for(const p of this.projectiles){p.x+=p.vx*dt;p.y+=p.vy*dt;p.life-=dt;
      if(p.fromPlayer){for(const e of this.enemies){if(!e.dead&&dist(p.x,p.y,e.x,e.y)<e.radius+p.radius){this.damageEnemy(e,p.damage,Math.atan2(p.vy,p.vx));p.life=0;break}}}
      else if(dist(p.x,p.y,this.player.x,this.player.y)<this.player.radius+p.radius){this.hurtPlayer(p.damage,p.x-p.vx*0.01,p.y-p.vy*0.01);p.life=0}
      if(this.isWallAt(p.x,p.y))p.life=0;
      if(p.kind==='fire'&&Math.random()<0.6)this.particles.push({x:p.x,y:p.y,vx:(Math.random()-0.5)*30,vy:(Math.random()-0.5)*30,life:0.25,maxLife:0.25,color:'#ff9d2e',size:3});
    }
    this.projectiles=this.projectiles.filter(p=>p.life>0);
    // particles / dmg
    for(const pt of this.particles){pt.x+=pt.vx*dt;pt.y+=pt.vy*dt;pt.vy+=160*dt;pt.life-=dt}
    this.particles=this.particles.filter(p=>p.life>0);
    for(const d of this.dmgNumbers){d.y+=d.vy*dt;d.life-=dt}
    this.dmgNumbers=this.dmgNumbers.filter(d=>d.life>0);
    // pickups magnet / pickup on E handled in interact; auto gold? keep E only for items, proximity auto for gold handled in kill
    // discovered tiles
    if(this.world.type==='dungeon'){const d=this.world.dungeon;const cx=Math.floor(this.player.x/TILE),cy=Math.floor(this.player.y/TILE);for(let y=cy-4;y<=cy+4;y++)for(let x=cx-4;x<=cx+4;x++)if(x>=0&&y>=0&&x<d.width&&y<d.height)d.explored[y*d.width+x]=1}
    // camera
    const vw=document.getElementById('game').width,vh=document.getElementById('game').height;
    this.camera.x=clamp(this.player.x-vw/2,0,Math.max(0,this.world.w-vw));this.camera.y=clamp(this.player.y-vh/2,0,Math.max(0,this.world.h-vh));
    if(this.world.w<=vw)this.camera.x=(this.world.w-vw)/2;if(this.world.h<=vh)this.camera.y=(this.world.h-vh)/2;
    UI.updateInteractPrompt();
  },
  updateEnemy(e,dt){
    e.hitFlash=Math.max(0,e.hitFlash-dt);e.attackCd=Math.max(0,e.attackCd-dt);e.walkPhase+=dt*8;
    const d=dist(e.x,e.y,this.player.x,this.player.y);
    if(d<340)e.aggro=true;
    if(!e.aggro)return;
    const ang=Math.atan2(this.player.y-e.y,this.player.x-e.x);
    if(e.behavior==='melee'||e.behavior==='boss'){
      if(d>e.radius+this.player.radius+2){this.collideMove(e,Math.cos(ang)*e.speed*dt,Math.sin(ang)*e.speed*dt)}
      if(d<e.radius+this.player.radius+8&&e.attackCd<=0){e.attackCd=e.type==='boss'?0.9:0.75;this.hurtPlayer(e.dmg,e.x,e.y)}
      if(e.type==='boss'&&e.shootCd!==undefined){e.shootCd-=dt;if(e.shootCd<=0&&d<380){e.shootCd=2.2;this.projectiles.push({x:e.x,y:e.y,vx:Math.cos(ang)*230,vy:Math.sin(ang)*230,radius:8,fromPlayer:false,damage:e.dmg,life:2.2,kind:'fire'});AudioSys.play('fire')}}
    }else if(e.behavior==='ranged'){
      if(d<150)this.collideMove(e,-Math.cos(ang)*e.speed*dt,-Math.sin(ang)*e.speed*dt);
      else if(d>260)this.collideMove(e,Math.cos(ang)*e.speed*dt,Math.sin(ang)*e.speed*dt);
      e.shootCd-=dt;
      if(e.shootCd<=0&&d<320){e.shootCd=2.4;this.projectiles.push({x:e.x,y:e.y,vx:Math.cos(ang)*240,vy:Math.sin(ang)*240,radius:6,fromPlayer:false,damage:e.dmg,life:2,kind:'spore'});AudioSys.play('fire')}
    }else if(e.behavior==='charger'){
      e.chargeCd-=dt;
      if(e.charging>0){e.charging-=dt;this.collideMove(e,Math.cos(e.chargeAng)*e.speed*2.1*dt,Math.sin(e.chargeAng)*e.speed*2.1*dt);if(dist(e.x,e.y,this.player.x,this.player.y)<e.radius+this.player.radius+4&&e.attackCd<=0){e.attackCd=0.6;this.hurtPlayer(e.dmg,e.x,e.y)}}
      else if(d<230&&e.chargeCd<=0){e.charging=0.45;e.chargeCd=2.6;e.chargeAng=ang}
      else if(d>e.radius+this.player.radius+2)this.collideMove(e,Math.cos(ang)*e.speed*dt,Math.sin(ang)*e.speed*dt);
    }
  },
  nearestInteractable(){
    const cands=[];
    if(this.world.type==='town'){for(const p of this.townProps){const d=dist(this.player.x,this.player.y,p.x,p.y);if(d<58)cands.push({kind:p.interact,ref:p,dist:d,label:p.name})}}
    else{const d=this.world.dungeon;
      if(dist(this.player.x,this.player.y,d.exit.x,d.exit.y)<50)cands.push({kind:'stairs',dist:dist(this.player.x,this.player.y,d.exit.x,d.exit.y),label:'Descend to Floor '+(d.floor+1)});
      if(dist(this.player.x,this.player.y,d.playerSpawn.x,d.playerSpawn.y)<50)cands.push({kind:'return',dist:dist(this.player.x,this.player.y,d.playerSpawn.x,d.playerSpawn.y),label:'Return to Town'});
      for(const ch of d.chests)if(!ch.opened&&dist(this.player.x,this.player.y,ch.x,ch.y)<46)cands.push({kind:'chestDrop',ref:ch,dist:dist(this.player.x,this.player.y,ch.x,ch.y),label:'Open Chest'});
      for(const pk of this.pickups)if(dist(this.player.x,this.player.y,pk.x,pk.y)<42)cands.push({kind:'pickup',ref:pk,dist:dist(this.player.x,this.player.y,pk.x,pk.y),label:pk.kind==='quest'?'Pick up '+(this.save.quest?this.save.quest.questItemName:'Quest item'):pk.kind==='potion'?'Pick up Health Potion':'Pick up '+pk.item.name});
    }
    cands.sort((a,b)=>a.dist-b.dist);return cands[0]||null;
  },
  doInteract(){
    const it=this.nearestInteractable();if(!it)return;
    if(it.kind==='quest')UI.openQuest();
    else if(it.kind==='merchant')UI.openMerchant();
    else if(it.kind==='chest')UI.openChest();
    else if(it.kind==='portal'){AudioSys.play('quest');this.enterDungeon(Math.max(1,this.save.highestDepth?1:1));this.save.currentFloor=1;/* first entry always floor 1; use enterDungeon(1) */ }
    else if(it.kind==='talk'){const lines={npc1:'"The deep\'s getting nastier. Mind your flanks!"',npc2:'"Moonpetals grow near crystals. Watch for spitters."',npc3:'"I saw a Guardian on floor five. Big fella. Bring a friend... or a bigger sword."'};UI.toast(it.ref.name+': '+ (lines[it.ref.id]||'...'));AudioSys.play('pickup')}
    else if(it.kind==='stairs'){this.enterDungeon(this.world.dungeon.floor+1)}
    else if(it.kind==='return'){this.enterTown(false)}
    else if(it.kind==='chestDrop'){it.ref.opened=true;AudioSys.play('chest');const rng=makeRng(Date.now()%88888+this.world.dungeon.floor);const loot=generateItem(rng,Math.max(1,this.save.level+Math.floor((this.world.dungeon.floor-1)/2)));this.save.gold+=rng.int(15,40)+this.world.dungeon.floor*5;if(this.save.inventory.length<24)this.save.inventory.push(loot);this.pickups.push({x:it.ref.x,y:it.ref.y-10,kind:'potion',item:makePotion(),bob:0});UI.toast('Chest: '+loot.name+' + gold!');this.persist();UI.updateAll()}
    else if(it.kind==='pickup'){const pk=it.ref;this.pickups=this.pickups.filter(p=>p!==pk);
      if(pk.kind==='potion'){if(this.save.inventory.length<24){this.save.inventory.push(pk.item);UI.toast('Picked up Health Potion (Q uses from potions count? — potions are also stored in bag)')}else UI.toast('Inventory full!')}
      else if(pk.kind==='item'){if(this.save.inventory.length<24){this.save.inventory.push(pk.item);UI.toast('Picked up '+pk.item.name)}else UI.toast('Inventory full!')}
      else if(pk.kind==='quest'){if(this.save.quest&&this.save.quest.kind==='collect'&&!this.save.quest.complete){this.save.quest.progress=Math.min(this.save.quest.target,this.save.quest.progress+1);UI.toast('Quest item collected! '+this.save.quest.progress+'/'+this.save.quest.target);UI.updateQuest()}else UI.toast('Quest item (no active collect quest)')}
      AudioSys.play('pickup');this.persist();UI.updateAll()}
  },
  // ---------- rendering ----------
  draw(){
    const cv=document.getElementById('game');const ctx=cv.getContext('2d');
    ctx.imageSmoothingEnabled=false;
    ctx.fillStyle='#07080d';ctx.fillRect(0,0,cv.width,cv.height);
    const shx=this.shake?(Math.random()-0.5)*this.shake:0,shy=this.shake?(Math.random()-0.5)*this.shake:0;
    ctx.save();ctx.translate(-Math.round(this.camera.x+shx),-Math.round(this.camera.y+shy));
    if(this.world.type==='town')this.drawTown(ctx);else this.drawDungeon(ctx);
    this.drawPickups(ctx);this.drawEnemies(ctx);this.drawPlayer(ctx);this.drawProjectiles(ctx);
    this.drawParticles(ctx);this.drawDmgNumbers(ctx);
    this.drawLighting(ctx);
    ctx.restore();
    // vignette
    const g=ctx.createRadialGradient(cv.width/2,cv.height/2,cv.height*0.45,cv.width/2,cv.height/2,cv.height*0.85);g.addColorStop(0,'rgba(0,0,0,0)');g.addColorStop(1,'rgba(0,0,0,0.45)');ctx.fillStyle=g;ctx.fillRect(0,0,cv.width,cv.height);
    if(this.state==='playing')UI.drawMinimap();
  },
  drawTown(ctx){
    // ground: warm cobblestone
    ctx.fillStyle='#3a2e1e';ctx.fillRect(0,0,this.world.w,this.world.h);
    const rng=makeRng(1234);
    for(let y=0;y<this.world.h;y+=32)for(let x=0;x<this.world.w;x+=32){ctx.fillStyle=rng.chance(0.5)?'#42331f':'#352818';ctx.fillRect(x+1,y+1,30,30);ctx.fillStyle='rgba(0,0,0,0.25)';ctx.fillRect(x,y,30,2);ctx.fillRect(x,y,2,30)}
    // plaza circle
    ctx.fillStyle='#5a4630';ctx.beginPath();ctx.ellipse(320,240,150,110,0,0,Math.PI*2);ctx.fill();ctx.strokeStyle='#8a6a2f';ctx.lineWidth=3;ctx.stroke();
    // houses (decorative blocks)
    const houses=[[60,60,110,80],[470,60,110,80],[60,330,100,70],[470,330,100,70]];
    for(const [hx,hy,hw,hh] of houses){ctx.fillStyle='#2e2014';ctx.fillRect(hx,hy,hw,hh);ctx.fillStyle='#4a3420';ctx.fillRect(hx,hy,hw,18);ctx.fillStyle='#6a4a26';ctx.beginPath();ctx.moveTo(hx-6,hy+18);ctx.lineTo(hx+hw/2,hy-16);ctx.lineTo(hx+hw+6,hy+18);ctx.closePath();ctx.fill();ctx.fillStyle='#ffcc33';ctx.fillRect(hx+hw/2-7,hy+30,14,18)}
    // braziers
    for(const [bx,by] of [[320,200],[140,240],[500,240]]){ctx.fillStyle='#222';ctx.fillRect(bx-6,by-6,12,12);ctx.fillStyle='#ff7b00';ctx.beginPath();ctx.arc(bx,by-4,7+Math.sin(this.time*6+bx)*1.5,0,Math.PI*2);ctx.fill();ctx.fillStyle='#ffe95a';ctx.beginPath();ctx.arc(bx,by-4,3.5,0,Math.PI*2);ctx.fill()}
    // portal
    const px=320,py=70;const pulse=1+Math.sin(this.time*3)*0.12;ctx.save();ctx.translate(px,py);ctx.scale(pulse,pulse);ctx.fillStyle='#4a1a8a';ctx.beginPath();ctx.ellipse(0,0,22,30,0,0,Math.PI*2);ctx.fill();ctx.fillStyle='#a855f7';ctx.beginPath();ctx.ellipse(0,0,15,23,0,0,Math.PI*2);ctx.fill();ctx.fillStyle='#e0b0ff';ctx.beginPath();ctx.ellipse(0,0,8,14,0,0,Math.PI*2);ctx.fill();ctx.restore();
    ctx.fillStyle='#ddd';ctx.font='bold 12px sans-serif';ctx.textAlign='center';ctx.fillText('⬇ DUNGEON',px,py-38);
    // chest
    ctx.fillStyle='#6a4a26';ctx.fillRect(305,108,30,18);ctx.fillStyle='#8a6a3a';ctx.fillRect(305,108,30,7);ctx.fillStyle='#ffd75a';ctx.fillRect(317,112,6,6);
    // NPCs
    for(const p of this.townProps){if(!p.sprite)continue;const spr=SPRITES[p.sprite];if(spr){const bob=Math.sin(this.time*2+p.x)*1.5;ctx.fillStyle='rgba(0,0,0,0.4)';ctx.beginPath();ctx.ellipse(p.x,p.y+18,14,5,0,0,Math.PI*2);ctx.fill();ctx.drawImage(spr,p.x-spr.width/2,p.y-spr.height/2+bob)}ctx.fillStyle='#fff';ctx.font='bold 11px sans-serif';ctx.textAlign='center';ctx.fillText(p.name,p.x,p.y-30)}
  },
  drawDungeon(ctx){
    const d=this.world.dungeon;
    // walls dark
    ctx.fillStyle='#0b0d12';ctx.fillRect(0,0,this.world.w,this.world.h);
    for(let ty=0;ty<d.height;ty++)for(let tx=0;tx<d.width;tx++){
      const t=d.tiles[ty*d.width+tx];const px=tx*TILE,py=ty*TILE;
      if(t===0){ctx.fillStyle='#161a24';ctx.fillRect(px,py,TILE,TILE);ctx.fillStyle='#1f2636';ctx.fillRect(px+2,py+2,TILE-4,TILE-4);if((tx+ty)%3===0){ctx.fillStyle='#232c42';ctx.fillRect(px+6,py+6,4,4)}continue}
      // floor
      const h=(tx*31+ty*17)%5;ctx.fillStyle=['#252a38','#282e3d','#232834','#2a303f','#262b38'][h];ctx.fillRect(px,py,TILE,TILE);
      ctx.fillStyle='rgba(255,255,255,0.03)';ctx.fillRect(px,py,TILE,2);
      if((tx*7+ty*13)%11===0){ctx.fillStyle='#3a5a3a';ctx.fillRect(px+8,py+10,5,3)} // moss
      if(t===2){ctx.fillStyle='#4a3a10';ctx.fillRect(px+4,py+4,24,24);ctx.fillStyle='#ffd75a';ctx.font='bold 20px sans-serif';ctx.textAlign='center';ctx.fillText('⬇',px+16,py+24)}
      if(t===3){ctx.fillStyle='#1a3a5a';ctx.beginPath();ctx.arc(px+16,py+16,12,0,Math.PI*2);ctx.fill();ctx.fillStyle='#6ec6ff';ctx.font='bold 14px sans-serif';ctx.textAlign='center';ctx.fillText('🏠',px+16,py+21)}
      if(t===4){ctx.fillStyle='#3a3a3a';for(let i=0;i<3;i++){ctx.beginPath();ctx.moveTo(px+6+i*9,py+24);ctx.lineTo(px+9+i*9,py+8);ctx.lineTo(px+12+i*9,py+24);ctx.closePath();ctx.fillStyle=Math.sin(this.time*2.4+tx)>0.4?'#c8c8c8':'#777';ctx.fill()}}
      if(t===5){ctx.fillStyle='#2a1a10';ctx.fillRect(px+4,py+20,24,8);ctx.fillStyle=Math.sin(this.time*1.6+ty)>0.55?'#ff7b00':'#6a3a10';ctx.beginPath();ctx.arc(px+16,py+16,6+Math.sin(this.time*4+tx)*2,0,Math.PI*2);ctx.fill()}
    }
    // props
    for(const p of d.props){const bob=Math.sin(this.time*2+p.phase)*1.2;
      if(p.type==='torch'){ctx.fillStyle='#4a2e14';ctx.fillRect(p.x-2,p.y-4,4,10);ctx.fillStyle='#ff7b00';ctx.beginPath();ctx.arc(p.x,p.y-8+bob*0.4,6+Math.sin(this.time*7+p.phase)*1.5,0,Math.PI*2);ctx.fill();ctx.fillStyle='#ffe95a';ctx.beginPath();ctx.arc(p.x,p.y-8,3,0,Math.PI*2);ctx.fill()}
      else if(p.type==='crystal'){ctx.fillStyle='#a855f7';ctx.beginPath();ctx.moveTo(p.x,p.y-14);ctx.lineTo(p.x+6,p.y);ctx.lineTo(p.x-6,p.y);ctx.closePath();ctx.fill();ctx.fillStyle='#e0b0ff';ctx.fillRect(p.x-2,p.y-10,3,8)}
      else if(p.type==='rubble'){ctx.fillStyle='#3a4050';ctx.fillRect(p.x-8,p.y-4,16,6);ctx.fillRect(p.x-4,p.y-8,8,4)}
      else if(p.type==='barrel'){ctx.fillStyle='#6a4a26';ctx.fillRect(p.x-8,p.y-10,16,16);ctx.fillStyle='#8a6a3a';ctx.fillRect(p.x-8,p.y-6,16,2)}
      else if(p.type==='bones'){ctx.fillStyle='#d8d0b8';ctx.fillRect(p.x-8,p.y-2,16,3);ctx.beginPath();ctx.arc(p.x-8,p.y-2,3,0,Math.PI*2);ctx.arc(p.x+8,p.y-2,3,0,Math.PI*2);ctx.fill()}
    }
    // chests
    for(const ch of d.chests){ctx.fillStyle=ch.opened?'#3a2a18':'#6a4a26';ctx.fillRect(ch.x-14,ch.y-10,28,18);ctx.fillStyle=ch.opened?'#2a1e10':'#ffd75a';ctx.fillRect(ch.x-3,ch.y-6,6,6);if(!ch.opened){ctx.fillStyle='#fff';ctx.font='bold 12px sans-serif';ctx.textAlign='center';ctx.fillText('📦',ch.x,ch.y-14)}}
  },
  drawPlayer(ctx){
    const p=this.player;if(!p)return;
    ctx.fillStyle='rgba(0,0,0,0.45)';ctx.beginPath();ctx.ellipse(p.x,p.y+16,14,5,0,0,Math.PI*2);ctx.fill();
    const spr=SPRITES.hero;const bob=p.moving?Math.sin(p.walkPhase)*2:Math.sin(this.time*2)*1;
    if(spr)ctx.drawImage(spr,Math.round(p.x-spr.width/2),Math.round(p.y-spr.height/2+bob));
    else{ctx.fillStyle='#3a6ac8';ctx.fillRect(p.x-10,p.y-14,20,28)}
    // dash trail / iframe glow
    if(this.dashTime>0){ctx.strokeStyle='rgba(110,198,255,0.8)';ctx.lineWidth=3;ctx.beginPath();ctx.arc(p.x,p.y,20,0,Math.PI*2);ctx.stroke()}
    if(this.iframes>0&&this.dashTime<=0){ctx.fillStyle='rgba(255,255,255,0.18)';ctx.beginPath();ctx.arc(p.x,p.y,18,0,Math.PI*2);ctx.fill()}
    // sword swing arc
    if(this.swingAnim>0){ctx.save();ctx.translate(p.x,p.y);ctx.rotate(this.swingAngle);ctx.strokeStyle='rgba(255,255,255,0.9)';ctx.lineWidth=4;ctx.beginPath();ctx.arc(0,0,38,-0.7,0.7);ctx.stroke();ctx.strokeStyle='rgba(255,215,90,0.5)';ctx.lineWidth=8;ctx.beginPath();ctx.arc(0,0,38,-0.5,0.5);ctx.stroke();ctx.restore()}
    // aim line subtle
    ctx.strokeStyle='rgba(255,255,255,0.12)';ctx.lineWidth=1;ctx.beginPath();ctx.moveTo(p.x,p.y);ctx.lineTo(this.mouse.wx,this.mouse.wy);ctx.stroke();
    // HP mini bar
    const pct=clamp(p.hp/this.maxHp(),0,1);ctx.fillStyle='#000';ctx.fillRect(p.x-16,p.y-32,32,5);ctx.fillStyle='#e74c3c';ctx.fillRect(p.x-15,p.y-31,30*pct,3);
  },
  drawEnemies(ctx){
    for(const e of this.enemies){
      ctx.fillStyle='rgba(0,0,0,0.45)';ctx.beginPath();ctx.ellipse(e.x,e.y+e.radius, e.radius,5,0,0,Math.PI*2);ctx.fill();
      const key=e.type==='chaser'?'hound':e.type==='spitter'?'spitter':e.type==='skitter'?'skitter':'boss';
      const spr=SPRITES[key];const bob=Math.sin(e.walkPhase)*2;
      if(spr)ctx.drawImage(spr,Math.round(e.x-spr.width/2),Math.round(e.y-spr.height/2+bob));
      if(e.elite){ctx.strokeStyle='#ffd75a';ctx.lineWidth=2;ctx.beginPath();ctx.arc(e.x,e.y,e.radius+6+Math.sin(this.time*4)*2,0,Math.PI*2);ctx.stroke();ctx.fillStyle='#ffd75a';ctx.font='bold 11px sans-serif';ctx.textAlign='center';ctx.fillText('★ ELITE',e.x,e.y-e.radius-12)}
      if(e.hitFlash>0){ctx.fillStyle='rgba(255,255,255,0.75)';ctx.beginPath();ctx.arc(e.x,e.y,e.radius+4,0,Math.PI*2);ctx.fill()}
      // telegraph for charger
      if(e.charging>0){ctx.strokeStyle='rgba(255,60,60,0.7)';ctx.lineWidth=2;ctx.beginPath();ctx.moveTo(e.x,e.y);ctx.lineTo(e.x+Math.cos(e.chargeAng)*60,e.y+Math.sin(e.chargeAng)*60);ctx.stroke()}
      const pct=clamp(e.hp/e.maxHp,0,1);ctx.fillStyle='#000';ctx.fillRect(e.x-e.radius-2,e.y-e.radius-10,e.radius*2+4,5);ctx.fillStyle=e.type==='boss'?'#ff7b00':'#c0392b';ctx.fillRect(e.x-e.radius-1,e.y-e.radius-9,(e.radius*2+2)*pct,3);
      if(e.type==='boss'){ctx.fillStyle='#ffb347';ctx.font='bold 13px sans-serif';ctx.textAlign='center';ctx.fillText('👹 EMBER GUARDIAN',e.x,e.y-e.radius-16)}
    }
  },
  drawProjectiles(ctx){
    for(const p of this.projectiles){
      if(p.kind==='fire'){ctx.fillStyle='#ff7b00';ctx.beginPath();ctx.arc(p.x,p.y,p.radius,0,Math.PI*2);ctx.fill();ctx.fillStyle='#ffe95a';ctx.beginPath();ctx.arc(p.x,p.y,p.radius*0.55,0,Math.PI*2);ctx.fill()}
      else{ctx.fillStyle='#7be382';ctx.beginPath();ctx.arc(p.x,p.y,p.radius,0,Math.PI*2);ctx.fill();ctx.fillStyle='#c8ffc8';ctx.beginPath();ctx.arc(p.x,p.y,p.radius*0.5,0,Math.PI*2);ctx.fill()}
    }
  },
  drawParticles(ctx){for(const p of this.particles){ctx.globalAlpha=clamp(p.life/p.maxLife,0,1);ctx.fillStyle=p.color;ctx.fillRect(p.x-p.size/2,p.y-p.size/2,p.size,p.size)}ctx.globalAlpha=1},
  drawDmgNumbers(ctx){ctx.textAlign='center';for(const d of this.dmgNumbers){ctx.globalAlpha=clamp(d.life/0.4,0,1);ctx.font='bold '+d.size+'px sans-serif';ctx.strokeStyle='#000';ctx.lineWidth=3;ctx.strokeText(d.text,d.x,d.y);ctx.fillStyle=d.color;ctx.fillText(d.text,d.x,d.y)}ctx.globalAlpha=1},
  drawPickups(ctx){
    for(const pk of this.pickups){const bob=Math.sin(this.time*3+pk.bob)*3;
      ctx.fillStyle='rgba(0,0,0,0.4)';ctx.beginPath();ctx.ellipse(pk.x,pk.y+8,10,3,0,0,Math.PI*2);ctx.fill();
      const icon=pk.kind==='quest'?(this.save.quest?this.save.quest.questItemIcon:'🔶'):pk.item.icon;
      ctx.font='20px sans-serif';ctx.textAlign='center';ctx.fillText(icon,pk.x,pk.y+bob);
      const col=pk.kind==='quest'?'#ffcc33':pk.item.rarity==='epic'?'#e07bff':pk.item.rarity==='rare'?'#ffd75a':pk.item.rarity==='magic'?'#6ec6ff':'#aaa';
      ctx.strokeStyle=col;ctx.lineWidth=2;ctx.beginPath();ctx.arc(pk.x,pk.y+bob-6,13,0,Math.PI*2);ctx.stroke();
    }
  },
  drawLighting(ctx){
    // dark overlay with holes (destination-out)
    const cv=document.getElementById('game');const off=document.createElement('canvas');off.width=cv.width;off.height=cv.height;const octx=off.getContext('2d');
    octx.fillStyle=this.world.type==='town'?'rgba(6,6,14,0.35)':'rgba(4,5,12,0.62)';octx.fillRect(0,0,cv.width,cv.height);
    octx.globalCompositeOperation='destination-out';
    const holes=[];
    if(this.player)holes.push([this.player.x-this.camera.x,this.player.y-this.camera.y,150]);
    if(this.world.type==='town'){for(const [bx,by] of [[320,200],[140,240],[500,240]])holes.push([bx-this.camera.x,by-this.camera.y,110]);holes.push([320-this.camera.x,70-this.camera.y,90])}
    else{for(const p of this.world.dungeon.props)if(p.type==='torch')holes.push([p.x-this.camera.x,p.y-this.camera.y,95]);for(const pk of this.pickups)holes.push([pk.x-this.camera.x,pk.y-this.camera.y,45]);for(const p of this.projectiles)holes.push([p.x-this.camera.x,p.y-this.camera.y,55]);holes.push([this.world.dungeon.exit.x-this.camera.x,this.world.dungeon.exit.y-this.camera.y,80])}
    for(const [hx,hy,r] of holes){if(hx<-r||hy<-r||hx>cv.width+r||hy>cv.height+r)continue;const g=octx.createRadialGradient(hx,hy,0,hx,hy,r);g.addColorStop(0,'rgba(255,255,255,1)');g.addColorStop(0.6,'rgba(255,255,255,0.55)');g.addColorStop(1,'rgba(255,255,255,0)');octx.fillStyle=g;octx.beginPath();octx.arc(hx,hy,r,0,Math.PI*2);octx.fill()}
    ctx.drawImage(off,0,0);
    // warm tint at player
    if(this.player){const g=ctx.createRadialGradient(this.player.x-this.camera.x,this.player.y-this.camera.y,0,this.player.x-this.camera.x,this.player.y-this.camera.y,140);g.addColorStop(0,'rgba(255,180,80,0.12)');g.addColorStop(1,'rgba(255,180,80,0)');ctx.fillStyle=g;ctx.fillRect(this.player.x-this.camera.x-140,this.player.y-this.camera.y-140,280,280)}
  }
};
// Input binding
function bindInput(){
  const cv=document.getElementById('game');
  window.addEventListener('keydown',e=>{
    if(['Space','ArrowUp','ArrowDown','ArrowLeft','ArrowRight','Tab'].includes(e.code))e.preventDefault();
    Game.keys[e.code]=true;
    if(e.code==='Space')Game.dash();
    if(e.code==='KeyQ')Game.usePotion();
    if(e.code==='KeyE')Game.doInteract();
    if(e.code==='KeyI')UI.toggleInventory();
    if(e.code==='KeyM')UI.toggleMap();
    if(e.code==='KeyN'){UI.toggleMute()}
    if(e.code==='Escape')UI.handleEscape();
    if(e.code==='Tab')UI.cycleInteract();
  });
  window.addEventListener('keyup',e=>{Game.keys[e.code]=false});
  cv.addEventListener('mousemove',e=>{const r=cv.getBoundingClientRect();Game.mouse.x=e.clientX-r.left;Game.mouse.y=e.clientY-r.top});
  cv.addEventListener('mousedown',e=>{AudioSys.init();if(Game.state!=='playing'||UI.anyOverlayOpen())return;if(e.button===0)Game.primaryAttack();if(e.button===2)Game.castFirebolt()});
  cv.addEventListener('contextmenu',e=>e.preventDefault());
  document.addEventListener('contextmenu',e=>{if(e.target===cv)e.preventDefault()});
  window.addEventListener('blur',()=>{Game.keys={}});
}
let lastTs=0;
function loop(ts){
  requestAnimationFrame(loop);
  const dt=Math.min(0.05,(ts-lastTs)/1000||0.016);lastTs=ts;
  if(Game.state==='playing'&&!UI.anyOverlayOpen())Game.update(dt);
  if(Game.player||Game.world)Game.draw();
}
if(typeof window!=='undefined'){
  window.addEventListener('DOMContentLoaded',()=>{initSprites();bindInput();requestAnimationFrame(loop)});
}