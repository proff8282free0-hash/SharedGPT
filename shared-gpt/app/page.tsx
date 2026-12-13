import { getChatGPTUser, chatGPTSignInPath, chatGPTSignOutPath } from "./chatgpt-auth";
import Chat from "./Chat";
import SiteTools from "./SiteTools";
export const dynamic = "force-dynamic";
export default async function Page({searchParams}:{searchParams:Promise<{join?:string,desktop?:string,classic?:string}>}) {
  const params=await searchParams;
  const desktop=params.desktop==="1", classic=!desktop&&params.classic==="1", join=typeof params.join==="string"?params.join.slice(0,128):"";
  const dest=desktop?"/?desktop=1":classic?"/?classic=1":join?"/?join="+encodeURIComponent(join):"/";
  const me=await getChatGPTUser();
  return <><Chat signed={!!me} signIn={chatGPTSignInPath(dest)} signOut={chatGPTSignOutPath("/")} desktop={desktop} classic={classic} join={join}/>{me && !desktop && !classic && !join && <SiteTools userId={me.userId}/>}</>;
}