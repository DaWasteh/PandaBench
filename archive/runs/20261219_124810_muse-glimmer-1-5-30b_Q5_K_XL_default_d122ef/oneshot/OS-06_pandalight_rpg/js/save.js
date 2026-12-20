// Persistence
const SAVE_KEY='emberdeep_save_v1';
const SAVE_VERSION=1;
function defaultSave(){
  return {version:SAVE_VERSION,seed:Math.floor(Math.random()*999999)+1,level:1,xp:0,gold:50,potions:3,inventory:[],equipment:{weapon:null,armor:null,accessory:null},storage:[],highestDepth:0,currentFloor:0,quest:null,questDone:0,settings:{muted:false,volume:0.7},createdAt:Date.now(),lastPlayed:Date.now(),merchantRefreshKey:'',shopStock:[]};
}
function validateSave(data){
  if(!data||typeof data!=='object')return null;
  if(data.version!==SAVE_VERSION)return null;
  if(typeof data.level!=='number'||data.level<1)return null;
  if(typeof data.gold!=='number'||data.gold<0)return null;
  if(!Array.isArray(data.inventory)||!Array.isArray(data.storage))return null;
  if(!data.equipment||typeof data.equipment!=='object')return null;
  return data;
}
function loadSave(){
  try{const raw=localStorage.getItem(SAVE_KEY);if(!raw)return null;return validateSave(JSON.parse(raw))}catch(e){console.warn('Save load failed',e);return null}
}
function writeSave(data){
  try{data.lastPlayed=Date.now();localStorage.setItem(SAVE_KEY,JSON.stringify(data));return true}catch(e){console.warn('Save write failed',e);return false}
}
function clearSave(){try{localStorage.removeItem(SAVE_KEY)}catch(e){}}
function serializeSave(data){return JSON.stringify(data)}
function deserializeSave(str){try{return validateSave(JSON.parse(str))}catch(e){return null}}
if(typeof module!=='undefined')module.exports={SAVE_KEY,SAVE_VERSION,defaultSave,validateSave,loadSave,writeSave,clearSave,serializeSave,deserializeSave};