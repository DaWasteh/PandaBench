// Item / enemy / quest definitions
const RARITIES={common:{name:'Common',color:'#d8d8d8',mult:1.0,chance:0.55},magic:{name:'Magic',color:'#6ec6ff',mult:1.35,chance:0.28},rare:{name:'Rare',color:'#ffd75a',mult:1.8,chance:0.12},epic:{name:'Epic',color:'#e07bff',mult:2.5,chance:0.05}};
const RARITY_ORDER=['common','magic','rare','epic'];
const WEAPON_BASES=[{name:'Rusty Sword',icon:'🗡',dmg:6},{name:'Iron Blade',icon:'⚔',dmg:10},{name:'Ember Sword',icon:'🔥',dmg:14},{name:'Frostbrand',icon:'❄',dmg:18},{name:'Void Reaver',icon:'🌀',dmg:24},{name:'Sunfall Greatblade',icon:'☀',dmg:32},{name:'Dawnbreaker',icon:'🌟',dmg:40}];
const ARMOR_BASES=[{name:'Cloth Vest',icon:'👕',def:2},{name:'Leather Armor',icon:'🧥',def:4},{name:'Chainmail',icon:'⛓',def:7},{name:'Emberplate',icon:'🛡',def:10},{name:'Dragon Scale',icon:'🐉',def:14},{name:'Aegis Plate',icon:'✨',def:18},{name:'Celestial Aegis',icon:'👑',def:24}];
const ACC_BASES=[{name:'Copper Ring',icon:'💍',bonus:'str'},{name:'Amulet of Might',icon:'📿',bonus:'str'},{name:'Ring of Swiftness',icon:'💫',bonus:'agi'},{name:'Band of Focus',icon:'🔮',bonus:'int'},{name:'Charm of Vitality',icon:'❤',bonus:'vit'},{name:'Eye of the Deep',icon:'👁',bonus:'int'},{name:'Crown of Embers',icon:'🔥',bonus:'str'}];
const ENEMY_DEFS={
  chaser:{name:'Cinder Hound',icon:'🐺',hp:26,dmg:9,speed:95,radius:14,xp:12,gold:[4,12],behavior:'melee',color:'#c0392b'},
  spitter:{name:'Spore Spitter',icon:'🍄',hp:20,dmg:8,speed:70,radius:13,xp:14,gold:[6,16],behavior:'ranged',color:'#27ae60'},
  skitter:{name:'Gloom Skitter',icon:'🕷',hp:16,dmg:11,speed:155,radius:11,xp:10,gold:[3,9],behavior:'charger',color:'#8e44ad'},
  boss:{name:'Ember Guardian',icon:'👹',hp:220,dmg:16,speed:75,radius:26,xp:120,gold:[60,120],behavior:'boss',color:'#e67e22'}
};
const QUEST_ITEM_DEFS=[{id:'ember_shard',name:'Ember Shard',icon:'🔶'},{id:'moonpetal',name:'Moonpetal',icon:'🌸'},{id:'void_crystal',name:'Void Crystal',icon:'🔮'},{id:'bone_torch',name:'Bone Torch',icon:'🕯'}];
const PREFIXES=['','Sturdy ','Keen ','Burning ','Frost ','Void ','Golden ','Ancient ','Radiant ','Shadow '];
function rollRarity(rng){let roll=rng();let acc=0;for(const k of RARITY_ORDER){acc+=RARITIES[k].chance;if(roll<=acc)return k}return 'common'}
function generateItem(rng,level,forceType){
  level=Math.max(1,level||1);
  const type=forceType||rng.pick(['weapon','armor','accessory']);
  const rarity=rollRarity(rng);
  const mult=RARITIES[rarity].mult;
  const idx=clamp(Math.floor((level-1)/2)+rng.int(0,1),0,WEAPON_BASES.length-1);
  let name,icon,stats={};
  if(type==='weapon'){const b=WEAPON_BASES[idx];name=PREFIXES[rng.int(0,PREFIXES.length-1)]+b.name;icon=b.icon;stats.damage=Math.round(b.dmg*mult*(0.9+rng()*0.3));stats.strBonus=rng.chance(0.5)?rng.int(1,3):0}
  else if(type==='armor'){const b=ARMOR_BASES[idx];name=PREFIXES[rng.int(0,PREFIXES.length-1)]+b.name;icon=b.icon;stats.defense=Math.round(b.def*mult*(0.9+rng()*0.3));stats.vitBonus=rng.chance(0.5)?rng.int(1,3):0}
  else{const b=ACC_BASES[rng.int(0,ACC_BASES.length-1)];name=b.name;icon=b.icon;const v=Math.round((2+level*0.6)*mult);if(b.bonus==='str')stats.strBonus=v;else if(b.bonus==='agi')stats.agiBonus=v;else if(b.bonus==='int')stats.intBonus=v;else stats.vitBonus=v}
  const id='item_'+Math.floor(Math.random()*1e9)+'_'+Date.now().toString(36);
  const price=Math.round((10+level*8+(rarity==='magic'?25:rarity==='rare'?70:rarity==='epic'?180:0))*(0.8+rng()*0.4));
  return {id,type,name,icon,rarity,level,stats,price,sellPrice:Math.max(1,Math.round(price*0.5))};
}
function makePotion(){return {id:'potion_'+Math.floor(Math.random()*1e9),type:'consumable',name:'Health Potion',icon:'🧪',rarity:'common',level:1,stats:{heal:45},price:25,sellPrice:12}}
function generateQuest(rng,playerLevel,highestDepth){
  const templates=['kill','collect','depth'];
  const kind=rng.pick(templates);
  const scale=Math.max(1,playerLevel);
  if(kind==='kill'){const types=['chaser','spitter','skitter'];const et=rng.pick(types);const count=rng.int(4,6)+Math.min(6,scale);return {kind:'kill',enemyType:et,enemyName:ENEMY_DEFS[et].name,target:count,progress:0,rewardGold:40+scale*15+count*4,rewardXp:30+scale*12+count*5,title:'Culling the Deep'}}
  if(kind==='collect'){const qi=rng.pick(QUEST_ITEM_DEFS);const count=rng.int(3,5)+Math.floor(scale/2);return {kind:'collect',questItemId:qi.id,questItemName:qi.name,questItemIcon:qi.icon,target:count,progress:0,rewardGold:50+scale*14+count*6,rewardXp:35+scale*12+count*6,title:'Gathering Relics'}}
  const depth=Math.max(1,highestDepth+1);return {kind:'depth',targetDepth:depth,target:depth,progress:Math.min(highestDepth,depth),rewardGold:60+scale*16+depth*12,rewardXp:40+scale*14+depth*8,title:'Delve Deeper'};
}
function xpForLevel(level){return Math.floor(60*Math.pow(1.35,level-1))}
function scaleEnemy(def,floor,elite){
  const hpMult=1+(floor-1)*0.22+(elite?0.9:0);const dmgMult=1+(floor-1)*0.09+(elite?0.45:0);
  return {hp:Math.round(def.hp*hpMult),dmg:Math.round(def.dmg*dmgMult),speed:def.speed+(elite?12:0),xp:Math.round(def.xp*(1+(floor-1)*0.15+(elite?1.2:0))),goldMin:Math.round(def.gold[0]*(1+(floor-1)*0.12+(elite?1:0))),goldMax:Math.round(def.gold[1]*(1+(floor-1)*0.12+(elite?1:0)))};
}
if(typeof module!=='undefined')module.exports={RARITIES,RARITY_ORDER,WEAPON_BASES,ARMOR_BASES,ACC_BASES,ENEMY_DEFS,QUEST_ITEM_DEFS,generateItem,makePotion,generateQuest,xpForLevel,scaleEnemy,rollRarity};