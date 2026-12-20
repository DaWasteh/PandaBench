// Node test runner — dependency-free, tests pure logic only
import {createRequire} from 'module';
const require=createRequire(import.meta.url);
global.makeRng=require('../js/rng.js').makeRng;global.mulberry32=require('../js/rng.js').mulberry32;global.hashSeed=require('../js/rng.js').hashSeed;global.clamp=require('../js/rng.js').clamp;global.dist=require('../js/rng.js').dist;global.angleTo=require('../js/rng.js').angleTo;
const data=require('../js/data.js');const dg=require('../js/dungeon.js');const sv=require('../js/save.js');
let passed=0,failed=0;
function test(name,fn){try{fn();passed++;console.log('  ✓ '+name)}catch(e){failed++;console.error('  ✗ '+name+': '+e.message)}}
function assert(c,m){if(!c)throw new Error(m||'assertion failed')}
console.log('Emberdeep tests');
test('same seed produces same layout',()=>{const a=dg.generateDungeon(12345,1),b=dg.generateDungeon(12345,1);assert(dg.dungeonSignature(a)===dg.dungeonSignature(b),'signatures differ')});
test('different seeds produce different layouts',()=>{let diff=0;for(let s=1;s<=10;s++){if(dg.dungeonSignature(dg.generateDungeon(s,1))!==dg.dungeonSignature(dg.generateDungeon(s+1000,1)))diff++}assert(diff>=8,'expected most different, got '+diff+'/10')});
test('10 consecutive floors reachable',()=>{for(let f=1;f<=10;f++){const d=dg.generateDungeon(4242,f);assert(dg.reachable(d,Math.floor(d.playerSpawn.x/32),Math.floor(d.playerSpawn.y/32),d.exit.tileX,d.exit.tileY),'floor '+f+' unreachable')}});
test('exit and spawn within bounds',()=>{for(let f=1;f<=10;f++){const d=dg.generateDungeon(777,f);assert(d.exit.tileX>=0&&d.exit.tileX<d.width&&d.exit.tileY>=0&&d.exit.tileY<d.height,'exit out of bounds');assert(d.playerSpawn.x>=0&&d.playerSpawn.x<d.width*32,'spawn out of bounds')}});
test('items have valid rarity and stats',()=>{const rng=global.makeRng(99);for(let i=0;i<50;i++){const it=data.generateItem(rng,5);assert(data.RARITY_ORDER.includes(it.rarity),'bad rarity '+it.rarity);assert(it.name.length>0,'empty name');assert(it.price>0&&it.sellPrice>0,'bad price');assert(it.icon,'missing icon')}});
test('save serialize/restore round-trip',()=>{const s=sv.defaultSave();s.level=7;s.gold=999;const r=sv.deserializeSave(sv.serializeSave(s));assert(r&&r.level===7&&r.gold===999,'roundtrip mismatch')});
test('invalid save rejected',()=>{assert(sv.deserializeSave('not json')===null);assert(sv.validateSave(null)===null);assert(sv.validateSave({version:999})===null)});
test('boss every 5 floors',()=>{assert(dg.generateDungeon(1,5).isBoss===true);assert(dg.generateDungeon(1,4).isBoss===false);assert(dg.generateDungeon(1,10).isBoss===true)});
test('quest generation valid',()=>{const rng=global.makeRng(5);for(let i=0;i<20;i++){const q=data.generateQuest(rng,3,2);assert(['kill','collect','depth'].includes(q.kind),'bad kind');assert(q.target>0&&q.rewardGold>0,'bad quest')}});
console.log('\n'+passed+' passed, '+failed+' failed');
if(failed)process.exit(1);