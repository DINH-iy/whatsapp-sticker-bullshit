// Device preferences for a full backup. Session-only values are never included.
const isAppKey=key=>/^(stickers\.|stick-it\.|stik-er-in\.|stikerin\.)/.test(key);
export function read(excluded){
    const result={};
    for(const key of Object.keys(localStorage))if(isAppKey(key)&&!excluded.includes(key))result[key]=localStorage.getItem(key);
    return result;
}
export function write(values,excluded){
    for(const [key,value] of Object.entries(values))
        if(isAppKey(key)&&!excluded.includes(key)&&typeof value==='string')localStorage.setItem(key,value);
}
// The restored app font also needs its file cached before the next start.
export function customFont(){
    try{const value=JSON.parse(localStorage.getItem('stickers.typography')||'null');return value?.font?.startsWith('custom-')?value.font:null;}
    catch{return null;}
}
export const applyFont=data=>window.stickerTypography.set(JSON.parse(localStorage.getItem('stickers.typography')),data);
