// Browser tests — loaded with ?test=1
(function(){
  function assert(c,m){if(!c)throw new Error(m||'assert failed')}
  try{
    const a=generateDungeon(12345,1),b=generateDungeon(12345,1),c=generateDungeon(99999,1);
    assert(dungeonSignature(a)===dungeonSignature(b),'same seed must match');
    assert(dungeonSignature(a)!==dungeonSignature(c),'different seeds should differ');
    for(let f=1;f<=10;f++){const d=generateDungeon(4242,f);assert(reachable(d,Math.floor(d.playerSpawn.x/32),Math.floor(d.playerSpawn.y/32),d.exit.tileX,d.exit.tileY),'floor '+f+' exit unreachable');assert(d.exit.tileX>=0&&d.exit.tileX<d.width,'exit in bounds')}
    const rng=makeRng(7);for(let i=0;i<30;i++){const it=generateItem(rng,3);assert(RARITY_ORDER.includes(it.rarity),'bad rarity');assert(typeof it.name==='string'&&it.name.length>0,'bad name');assert(it.price>0,'bad price')}
    const s=defaultSave();const restored=deserializeSave(serializeSave(s));assert(restored&&restored.level===1,'save roundtrip');
    const bad=deserializeSave('not json');assert(bad===null,'bad save must be null');
    console.log('%cEMBERDEEP TESTS: ALL PASSED','color:#7be382;font-weight:bold');
    const t=document.createElement('div');t.style.cssText='position:fixed;left:50%;top:20px;transform:translateX(-50%);background:#0a2a0a;border:2px solid #7be382;padding:12px 20px;z-index:9999;font-weight:bold';t.textContent='✅ Tests passed: determinism, reachability (10 floors), items, save round-trip';document.body.appendChild(t);
  }catch(e){console.error('TEST FAILED',e);const t=document.createElement('div');t.style.cssText='position:fixed;left:50%;top:20px;transform:translateX(-50%);background:#2a0a0a;border:2px solid #ff5555;padding:12px 20px;z-index:9999;font-weight:bold';t.textContent='❌ Test failed: '+e.message;document.body.appendChild(t)}
})();