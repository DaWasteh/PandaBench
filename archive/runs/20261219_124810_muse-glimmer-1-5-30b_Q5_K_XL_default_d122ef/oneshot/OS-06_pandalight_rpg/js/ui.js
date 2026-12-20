// UI management: HUD, panels, shop, chest, quests, map
const UI={
  anyOverlayOpen(){return document.querySelector('.overlay.open')!==null},
  toast(msg){const t=document.getElementById('toast');t.textContent=msg;t.style.display='block';clearTimeout(this._toastT);this._toastT=setTimeout(()=>t.style.display='none',2600)},
  updateAll(){this.updateHUD();this.updateQuest();this.updateSeedLabel()},
  updateHUD(){
    if(!Game.player||!Game.save)return;
    document.getElementById('hpFill').style.width=clamp(Game.player.hp/Game.maxHp()*100,0,100)+'%';
    document.getElementById('hpLabel').textContent='HP '+Math.ceil(Game.player.hp)+' / '+Game.maxHp();
    document.getElementById('mpFill').style.width=clamp(Game.player.mp/Game.maxMp()*100,0,100)+'%';
    document.getElementById('mpLabel').textContent='MP '+Math.floor(Game.player.mp)+' / '+Game.maxMp();
    document.getElementById('xpFill').style.width=clamp(Game.save.xp/xpForLevel(Game.save.level)*100,0,100)+'%';
    document.getElementById('goldVal').textContent=Game.save.gold;
    document.getElementById('potVal').textContent=Game.save.potions;
    document.getElementById('depthVal').textContent=Game.world&&Game.world.type==='dungeon'?'Floor '+Game.world.dungeon.floor:'Town';
    const d=Game.derived();document.getElementById('attrVal').textContent='STR '+d.str+' • AGI '+d.agi+' • INT '+d.int+' • VIT '+d.vit;
    const hud=document.querySelector('#hudInfo');if(hud)hud.childNodes[0].textContent='Lv '+Game.save.level+'  •  Gold: ';
    // simpler: first text node handling fallback
  },
  updateSeedLabel(){
    const el=document.getElementById('seedLabel');if(!Game.save)return;
    el.textContent='Seed: '+Game.save.seed+'  •  Floor: '+(Game.world&&Game.world.type==='dungeon'?'Dungeon '+Game.world.dungeon.floor:'Town')+'  •  Lv '+Game.save.level;
  },
  updateQuest(){
    const el=document.getElementById('questText');if(!Game.save)return;
    const q=Game.save.quest;
    if(!q){el.textContent='No active quest. Talk to Elder Maren.';return}
    if(q.kind==='kill')el.textContent=q.title+': Slay '+q.progress+'/'+q.target+' '+q.enemyName+' — reward '+q.rewardGold+'g, '+q.rewardXp+' XP';
    else if(q.kind==='collect')el.textContent=q.title+': Collect '+q.progress+'/'+q.target+' '+q.questItemName+' — reward '+q.rewardGold+'g, '+q.rewardXp+' XP';
    else el.textContent=q.title+': Reach floor '+q.target+' (deepest: '+Game.save.highestDepth+') — reward '+q.rewardGold+'g, '+q.rewardXp+' XP';
    if(q.progress>=q.target)el.innerHTML=el.textContent+' <b style="color:#7be382">✔ COMPLETE — return to Elder Maren!</b>';
  },
  updateInteractPrompt(){
    const it=Game.nearestInteractable();const box=document.getElementById('interactPrompt');
    if(it&&Game.state==='playing'&&!this.anyOverlayOpen()){document.getElementById('interactText').textContent=it.label;box.style.display='block'}
    else box.style.display='none';
  },
  cycleInteract(){const it=Game.nearestInteractable();if(it)this.toast('Nearest: '+it.label+' — press E');else this.toast('Nothing nearby to interact with.')},
  // inventory
  toggleInventory(){if(document.getElementById('inventoryScreen').classList.contains('open'))this.closeInventory();else this.openInventory()},
  openInventory(){this.renderInventory();document.getElementById('inventoryScreen').classList.add('open');Game.state='playing'},
  closeInventory(){document.getElementById('inventoryScreen').classList.remove('open')},
  renderInventory(){
    const s=Game.save;const d=Game.derived();
    document.getElementById('invStats').innerHTML='Lv <b>'+s.level+'</b> • STR '+d.str+' • AGI '+d.agi+' • INT '+d.int+' • VIT '+d.vit+' • ATK '+Game.weaponDamage()+' • DEF '+Game.armorDefense()+' • Max HP '+Game.maxHp()+' • Max MP '+Game.maxMp();
    document.getElementById('invGold').textContent=s.gold;document.getElementById('invPot').textContent=s.potions;
    document.getElementById('invCount').textContent='('+s.inventory.length+'/24)';
    const er=document.getElementById('equipRow');er.innerHTML='';
    for(const slot of ['weapon','armor','accessory']){const it=s.equipment[slot];const div=document.createElement('div');div.className='equipBox';div.innerHTML='<div style="color:#ffb347;font-weight:800">'+slot.toUpperCase()+'</div>'+(it?'<div style="font-size:28px">'+it.icon+'</div><div class="r-'+it.rarity+'">'+it.name+'</div><div style="font-size:12px">'+this.describeStats(it)+'</div>':'<div style="font-size:28px">—</div><div style="color:#888">Empty</div>');er.appendChild(div)}
    const grid=document.getElementById('invGrid');grid.innerHTML='';
    s.inventory.forEach((it,i)=>{
      const div=document.createElement('div');div.className='slot '+it.rarity+(Game.selectedInv===i?' selected':'');
      div.innerHTML='<div class="ico">'+it.icon+'</div><div class="nm r-'+it.rarity+'">'+it.name+'</div>';
      div.onclick=()=>{Game.selectedInv=i;this.renderInventory()};
      div.ondblclick=()=>this.equipSelected();
      div.onmouseenter=e=>this.showTooltip(e,it);div.onmouseleave=()=>this.hideTooltip();
      grid.appendChild(div);
    });
    for(let i=s.inventory.length;i<24;i++){const div=document.createElement('div');div.className='slot empty';div.innerHTML='<div style="color:#444">·</div>';grid.appendChild(div)}
  },
  describeStats(it){if(!it||!it.stats)return '';const parts=[];if(it.stats.damage)parts.push('DMG '+it.stats.damage);if(it.stats.defense)parts.push('DEF '+it.stats.defense);if(it.stats.strBonus)parts.push('STR +'+it.stats.strBonus);if(it.stats.agiBonus)parts.push('AGI +'+it.stats.agiBonus);if(it.stats.intBonus)parts.push('INT +'+it.stats.intBonus);if(it.stats.vitBonus)parts.push('VIT +'+it.stats.vitBonus);if(it.stats.heal)parts.push('Heal '+it.stats.heal);return parts.join(' • ')},
  showTooltip(e,it){
    const tip=document.getElementById('tooltip');const eq=Game.save.equipment[it.type];
    let html='<div class="tname r-'+it.rarity+'">'+it.icon+' '+it.name+'</div><div>'+RARITIES[it.rarity].name+' • '+it.type+' • Lv '+it.level+'</div><div class="stat">'+this.describeStats(it)+'</div><div>Sell: '+it.sellPrice+'g</div>';
    if(eq&&eq.id!==it.id){html+='<hr style="border-color:#444"><div>Equipped: <b>'+eq.name+'</b></div><div>'+this.describeStats(eq)+'</div>';if(it.stats.damage&&eq.stats.damage)html+='<div class="'+(it.stats.damage>eq.stats.damage?'stat':'bad')+'">DMG '+(it.stats.damage-eq.stats.damage>=0?'+':'')+(it.stats.damage-eq.stats.damage)+'</div>';if(it.stats.defense&&eq.stats.defense)html+='<div class="'+(it.stats.defense>eq.stats.defense?'stat':'bad')+'">DEF '+(it.stats.defense-eq.stats.defense>=0?'+':'')+(it.stats.defense-eq.stats.defense)+'</div>'}
    tip.innerHTML=html;tip.style.display='block';tip.style.left=Math.min(window.innerWidth-320,e.clientX+14)+'px';tip.style.top=Math.min(window.innerHeight-220,e.clientY+14)+'px';
  },
  hideTooltip(){document.getElementById('tooltip').style.display='none'},
  equipSelected(){
    const i=Game.selectedInv;if(i<0||i>=Game.save.inventory.length)return;const it=Game.save.inventory[i];
    if(it.type==='consumable'){Game.usePotion();return}
    const old=Game.save.equipment[it.type];Game.save.equipment[it.type]=it;Game.save.inventory.splice(i,1);if(old)Game.save.inventory.push(old);
    AudioSys.play('pickup');Game.selectedInv=-1;Game.persist();this.renderInventory();this.updateAll();
  },
  useSelected(){const i=Game.selectedInv;if(i<0||i>=Game.save.inventory.length)return;const it=Game.save.inventory[i];if(it.type==='consumable'){Game.save.inventory.splice(i,1);Game.save.potions++;Game.selectedInv=-1;Game.persist();this.renderInventory();this.updateAll()}else this.toast('Only potions can be used from the bag. Press Q to drink a potion.')},
  dropSelected(){const i=Game.selectedInv;if(i<0||i>=Game.save.inventory.length)return;Game.save.inventory.splice(i,1);Game.selectedInv=-1;Game.persist();this.renderInventory();this.updateAll()},
  // merchant
  openMerchant(){Game.refreshShopIfNeeded();this.renderShop();document.getElementById('merchantScreen').classList.add('open')},
  renderShop(){
    const s=Game.save;document.getElementById('shopGold').textContent=s.gold;
    document.getElementById('shopRefreshInfo').textContent='Stock refreshes on level-up / new deepest floor. Current key: '+s.merchantRefreshKey;
    const buy=document.getElementById('shopBuyList');buy.innerHTML='';
    s.shopStock.forEach((it,idx)=>{
      const row=document.createElement('div');row.className='shopItem'+(s.gold<it.price?' unafford':'');
      row.innerHTML='<span style="font-size:22px">'+it.icon+'</span><span style="flex:1"><b class="r-'+it.rarity+'">'+it.name+'</b> <span style="color:#888">('+it.type+', '+RARITIES[it.rarity].name+')</span><br><span style="font-size:12px">'+this.describeStats(it)+'</span></span><b style="color:'+(s.gold>=it.price?'#ffd75a':'#ff6666')+'">'+it.price+'g</b>';
      const btn=document.createElement('button');btn.textContent='Buy';btn.disabled=s.gold<it.price||s.inventory.length>=24;btn.onclick=()=>{if(s.gold<it.price||s.inventory.length>=24){AudioSys.play('error');return}s.gold-=it.price;s.inventory.push(it);s.shopStock.splice(idx,1);AudioSys.play('buy');Game.persist();this.renderShop();this.updateAll()};
      row.appendChild(btn);buy.appendChild(row);
    });
    if(!s.shopStock.length)buy.innerHTML='<p style="color:#888">Sold out! Refresh stock.</p>';
    const grid=document.getElementById('shopSellGrid');grid.innerHTML='';
    s.inventory.forEach((it,i)=>{
      const div=document.createElement('div');div.className='slot '+it.rarity;div.innerHTML='<div class="ico">'+it.icon+'</div><div class="nm r-'+it.rarity+'">'+it.name+'</div><div style="color:#ffd75a;font-size:11px">'+it.sellPrice+'g</div>';
      div.onclick=()=>{s.gold+=it.sellPrice;s.inventory.splice(i,1);AudioSys.play('gold');Game.persist();this.renderShop();this.updateAll()};
      div.onmouseenter=e=>this.showTooltip(e,it);div.onmouseleave=()=>this.hideTooltip();
      grid.appendChild(div);
    });
    for(let i=s.inventory.length;i<12;i++){const d=document.createElement('div');d.className='slot empty';grid.appendChild(d)}
  },
  // chest
  openChest(){this.renderChest();document.getElementById('chestScreen').classList.add('open')},
  renderChest(){
    const s=Game.save;document.getElementById('chestInvCount').textContent=s.inventory.length+'/24';document.getElementById('chestStorCount').textContent=s.storage.length+'/36';
    const inv=document.getElementById('chestInvGrid');inv.innerHTML='';
    s.inventory.forEach((it,i)=>{const div=document.createElement('div');div.className='slot '+it.rarity;div.innerHTML='<div class="ico">'+it.icon+'</div><div class="nm r-'+it.rarity+'">'+it.name+'</div>';div.onclick=()=>{if(s.storage.length>=36){this.toast('Storage full!');return}s.storage.push(it);s.inventory.splice(i,1);Game.persist();this.renderChest();this.updateAll()};div.onmouseenter=e=>this.showTooltip(e,it);div.onmouseleave=()=>this.hideTooltip();inv.appendChild(div)});
    for(let i=s.inventory.length;i<24;i++){const d=document.createElement('div');d.className='slot empty';inv.appendChild(d)}
    const st=document.getElementById('chestStorGrid');st.innerHTML='';
    s.storage.forEach((it,i)=>{const div=document.createElement('div');div.className='slot '+it.rarity;div.innerHTML='<div class="ico">'+it.icon+'</div><div class="nm r-'+it.rarity+'">'+it.name+'</div>';div.onclick=()=>{if(s.inventory.length>=24){this.toast('Inventory full!');return}s.inventory.push(it);s.storage.splice(i,1);Game.persist();this.renderChest();this.updateAll()};div.onmouseenter=e=>this.showTooltip(e,it);div.onmouseleave=()=>this.hideTooltip();st.appendChild(div)});
    for(let i=s.storage.length;i<36;i++){const d=document.createElement('div');d.className='slot empty';st.appendChild(d)}
  },
  // quest
  openQuest(){
    const s=Game.save;const dlg=document.getElementById('questDialogue');const act=document.getElementById('questActions');act.innerHTML='';
    if(!s.quest){dlg.textContent='The Emberdeep hungers, traveler. Take a quest and prove yourself.';const b=document.createElement('button');b.textContent='Accept New Quest';b.className='primary';b.onclick=()=>{s.quest=generateQuest(makeRng(Date.now()%99999),s.level,s.highestDepth);Game.persist();this.openQuest();this.updateQuest()};act.appendChild(b)}
    else{
      const q=s.quest;const complete=q.progress>=q.target;
      if(q.kind==='kill')dlg.innerHTML='Slay <b>'+q.target+'</b> '+q.enemyName+' (progress: '+q.progress+'/'+q.target+'). Return when done.';
      else if(q.kind==='collect')dlg.innerHTML='Collect <b>'+q.target+'</b> '+q.questItemName+' (progress: '+q.progress+'/'+q.target+'). They drop from dungeon foes.';
      else dlg.innerHTML='Delve to <b>floor '+q.target+'</b>. Deepest reached so far: '+s.highestDepth+'.';
      if(complete){dlg.innerHTML+='<br><b style="color:#7be382">Quest complete! Reward: '+q.rewardGold+' gold, '+q.rewardXp+' XP.</b>';const b=document.createElement('button');b.textContent='✔ Turn In Quest';b.className='primary';b.onclick=()=>{s.gold+=q.rewardGold;Game.gainXp(q.rewardXp);s.questDone++;s.quest=null;AudioSys.play('quest');Game.persist();this.openQuest();this.updateAll()};act.appendChild(b)}
      else{const b=document.createElement('button');b.textContent='Abandon Quest';b.onclick=()=>{s.quest=null;Game.persist();this.openQuest();this.updateQuest()};act.appendChild(b)}
      const hint=document.createElement('p');hint.style.marginTop='8px';hint.style.color='#888';hint.textContent='Only one active quest at a time. A new quest is offered after turn-in.';act.appendChild(hint);
    }
    document.getElementById('questScreen').classList.add('open');
  },
  // map
  toggleMap(){const el=document.getElementById('mapScreen');if(el.classList.contains('open'))el.classList.remove('open');else{this.renderBigMap();el.classList.add('open')}},
  renderBigMap(){
    const cv=document.getElementById('bigMap');const ctx=cv.getContext('2d');ctx.imageSmoothingEnabled=false;
    if(Game.world.type==='town'){document.getElementById('mapInfo').textContent='Emberford Town — safe. Services: Elder, Merchant, Chest, Portal.';ctx.fillStyle='#3a2e1e';ctx.fillRect(0,0,cv.width,cv.height);ctx.fillStyle='#ffb347';ctx.font='bold 28px sans-serif';ctx.textAlign='center';ctx.fillText('🏘 EMBERFORD',320,240);ctx.fillStyle='#fff';ctx.font='16px sans-serif';ctx.fillText('You are here • Portal north • Services all around',320,275);return}
    const d=Game.world.dungeon;document.getElementById('mapInfo').textContent='Floor '+d.floor+' • Seed '+Game.save.seed+(d.isBoss?' • GUARDIAN FLOOR':'');
    const sx=cv.width/d.width,sy=cv.height/d.height;
    for(let y=0;y<d.height;y++)for(let x=0;x<d.width;x++){const t=d.tiles[y*d.width+x];const ex=d.explored[y*d.width+x];if(!ex&&t!==2){ctx.fillStyle='#111';ctx.fillRect(x*sx,y*sy,sx,sy);continue}ctx.fillStyle=t===0?'#1a2030':t===2?'#ffd75a':t===3?'#6ec6ff':t===4?'#888':t===5?'#ff7b00':'#3a4152';ctx.fillRect(x*sx,y*sy,sx,sy)}
    ctx.fillStyle='#ff5555';ctx.beginPath();ctx.arc(Game.player.x/TILE*sx,Game.player.y/TILE*sy,5,0,Math.PI*2);ctx.fill();
  },
  drawMinimap(){
    const cv=document.getElementById('minimap');const ctx=cv.getContext('2d');ctx.imageSmoothingEnabled=false;
    if(Game.world.type==='town'){ctx.fillStyle='#3a2e1e';ctx.fillRect(0,0,cv.width,cv.height);ctx.fillStyle='#ff5555';ctx.fillRect(clamp(Game.player.x/Game.world.w*cv.width-3,0,cv.width-6),clamp(Game.player.y/Game.world.h*cv.height-3,0,cv.height-6),6,6);return}
    const d=Game.world.dungeon;const sx=cv.width/d.width,sy=cv.height/d.height;
    ctx.fillStyle='#05060a';ctx.fillRect(0,0,cv.width,cv.height);
    for(let y=0;y<d.height;y++)for(let x=0;x<d.width;x++){if(!d.explored[y*d.width+x])continue;const t=d.tiles[y*d.width+x];ctx.fillStyle=t===0?'#1c2333':t===2?'#ffd75a':t===3?'#6ec6ff':'#4a5468';ctx.fillRect(x*sx,y*sy,Math.ceil(sx),Math.ceil(sy))}
    ctx.fillStyle='#ff5555';ctx.fillRect(Game.player.x/TILE*sx-2,Game.player.y/TILE*sy-2,4,4);
  },
  handleEscape(){
    if(document.getElementById('confirmScreen').classList.contains('open')){document.getElementById('confirmScreen').classList.remove('open');return}
    const overlays=['inventoryScreen','merchantScreen','chestScreen','questScreen','mapScreen','helpScreen'];
    for(const id of overlays)if(document.getElementById(id).classList.contains('open')){document.getElementById(id).classList.remove('open');return}
    if(document.getElementById('pauseScreen').classList.contains('open')){document.getElementById('pauseScreen').classList.remove('open');Game.state='playing';return}
    if(Game.state==='playing'){this.openPause()}
  },
  openPause(){
    Game.state='paused';
    document.getElementById('pauseInfo').innerHTML='Level '+Game.save.level+' • Seed '+Game.save.seed+' • '+(Game.world.type==='dungeon'?'Floor '+Game.world.dungeon.floor:'Town')+' • Highest depth: '+Game.save.highestDepth+' • Gold: '+Game.save.gold;
    document.getElementById('pauseScreen').classList.add('open');
  },
  toggleMute(){AudioSys.muted=!AudioSys.muted;if(Game.save){Game.save.settings.muted=AudioSys.muted;Game.persist()}this.syncMuteButtons();this.toast(AudioSys.muted?'🔇 Sound muted':'🔊 Sound on')},
  syncMuteButtons(){const t=AudioSys.muted?'🔇 Sound: Off':'🔊 Sound: On';document.getElementById('btnMute').textContent=t;document.getElementById('btnPauseMute').textContent=t;document.getElementById('btnPauseVolume').textContent='Volume: '+Math.round(AudioSys.volume*100)+'%'}
};
function bindUI(){
  const $=id=>document.getElementById(id);
  $('btnNewGame').onclick=()=>{AudioSys.init();$('titleScreen').classList.remove('open');Game.newGame();UI.toast('New game started! Talk to Elder Maren.')};
  $('btnContinue').onclick=()=>{if(Game.continueGame()){$('titleScreen').classList.remove('open');UI.toast('Welcome back, hero!')}else UI.toast('No save found — start a New Game.')};
  $('btnTitleHelp').onclick=()=>$('helpScreen').classList.add('open');
  $('btnHelp').onclick=()=>$('helpScreen').classList.add('open');
  $('btnCloseHelp').onclick=()=>$('helpScreen').classList.remove('open');
  $('btnPause').onclick=()=>{if(Game.state==='playing')UI.openPause();else if(Game.state==='paused'){$('pauseScreen').classList.remove('open');Game.state='playing'}};
  $('btnResume').onclick=()=>{$('pauseScreen').classList.remove('open');Game.state='playing'};
  $('btnPauseHelp').onclick=()=>$('helpScreen').classList.add('open');
  $('btnPauseSave').onclick=()=>Game.saveNow();
  $('btnPauseReset').onclick=()=>$('confirmScreen').classList.add('open');
  $('btnResetSave').onclick=()=>$('confirmScreen').classList.add('open');
  $('btnConfirmReset').onclick=()=>{clearSave();$('confirmScreen').classList.remove('open');$('pauseScreen').classList.remove('open');$('titleScreen').classList.add('open');Game.state='title';Game.player=null;Game.world=null;UI.toast('Save deleted. Start a New Game.')};
  $('btnCancelReset').onclick=()=>$('confirmScreen').classList.remove('open');
  $('btnRespawn').onclick=()=>Game.respawn();
  $('btnDeathHelp').onclick=()=>$('helpScreen').classList.add('open');
  $('btnEquipSelected').onclick=()=>UI.equipSelected();
  $('btnUseSelected').onclick=()=>UI.useSelected();
  $('btnDropSelected').onclick=()=>UI.dropSelected();
  $('btnCloseInv').onclick=()=>UI.closeInventory();
  $('btnCloseShop').onclick=()=>$('merchantScreen').classList.remove('open');
  $('btnCloseChest').onclick=()=>$('chestScreen').classList.remove('open');
  $('btnCloseQuest').onclick=()=>$('questScreen').classList.remove('open');
  $('btnCloseMap').onclick=()=>$('mapScreen').classList.remove('open');
  $('btnRefreshStock').onclick=()=>{Game.save.shopStock=Game.generateShopStock();Game.persist();UI.renderShop();UI.toast('Stock refreshed!')};
  $('btnMute').onclick=()=>UI.toggleMute();
  $('btnPauseMute').onclick=()=>UI.toggleMute();
  $('btnPauseVolume').onclick=()=>{AudioSys.volume=AudioSys.volume>=0.9?0.3:AudioSys.volume+0.2;if(Game.save){Game.save.settings.volume=AudioSys.volume;Game.persist()}UI.syncMuteButtons()};
  // continue info
  const s=loadSave();if(s){$('btnContinue').disabled=false;$('continueInfo').textContent='Save found: Lv '+s.level+' • '+s.gold+' gold • Depth '+s.highestDepth+' • Seed '+s.seed}else{$('btnContinue').disabled=true;$('continueInfo').textContent='No save found yet.'}
  UI.syncMuteButtons();
}
if(typeof window!=='undefined')window.addEventListener('DOMContentLoaded',bindUI);