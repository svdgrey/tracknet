from pathlib import Path
import re,hashlib,sys
root=Path('.local/legacy-stop-oracle'); root.mkdir(exist_ok=True)
old=Path(sys.argv[1] if len(sys.argv)>1 else '../tracknet.old/backend/src/main/java/com/vitex/tracknet')
for relative in ['reports/MobileLegend.java','model/osrm/LegendStep.java']:
    source=(old/relative).read_text(encoding='utf-8')
    print(relative,hashlib.sha256(source.encode()).hexdigest())
    source=re.sub(r'^import com.fasterxml.jackson.annotation.*;\s*','',source,flags=re.M)
    source=re.sub(r'^\s*@Json[^\n]*','',source,flags=re.M)
    (root/Path(relative).name).write_text(source,encoding='utf-8')
(root/'Position.java').write_text('''package com.vitex.tracknet.model;
import java.util.Date;
public class Position {
 private final Date time; private final int speed,distance,index;
 public Position(long seconds,int speed,int distance,int index){this.time=new Date(seconds*1000);this.speed=speed;this.distance=distance;this.index=index;}
 public Integer getSpeed(){return speed;} public int getDistance(){return distance;} public int getIndex(){return index;}
 public Position getPositionId(){return this;} public Date getTime(){return time;}
}''',encoding='utf-8')
(root/'Oracle.java').write_text('''import com.vitex.tracknet.reports.MobileLegend;
import com.vitex.tracknet.model.Position;
import com.vitex.tracknet.model.osrm.LegendStep;
import java.util.*;
public class Oracle {
 public static void main(String[] args){
  Random random=new Random(20261203);System.out.print("[");
  for(int c=0;c<100;c++){
   if(c>0)System.out.print(",");
   List<Position> positions=new ArrayList<>();long seconds=0, distance=0,speedSum=0;int maxSpeed=0;
   System.out.print("{\\"points\\":[");
   for(int i=0;i<c;i++){
    int[] intervals={0,1,30,59,60,61,299,300,301,3600,86400};
    seconds+=intervals[random.nextInt(intervals.length)];int[] speeds={0,0,0,4,5,10,30,60};int speed=speeds[random.nextInt(speeds.length)],d=random.nextInt(501);
    positions.add(new Position(seconds,speed,d,i));distance+=d;speedSum+=speed;maxSpeed=Math.max(maxSpeed,speed);
    if(i>0)System.out.print(",");System.out.print("["+seconds+","+speed+","+d+"]");
   }
   List<LegendStep> steps=new MobileLegend(positions,new Date(0),new Date(seconds*1000)).getSteps();long move=0,full=0;
   for(LegendStep step:steps)move+=step.getTimeSec();
   if(!steps.isEmpty())full=(steps.get(steps.size()-1).endTime.getTime()-steps.get(0).beginTime.getTime())/1000;
   System.out.print("],\\"summary\\":["+steps.size()+","+move+","+full+","+distance+","+(positions.isEmpty()?0:speedSum/positions.size())+","+maxSpeed+"],\\"stops\\":[");
   for(int i=1;i<steps.size();i++){
    if(i>1)System.out.print(",");LegendStep prev=steps.get(i-1),next=steps.get(i);
    System.out.print("["+prev.endTime.getTime()/1000+","+next.beginTime.getTime()/1000+","+prev.getEndPosition().getIndex()+"]");
   }
   System.out.print("],\\\"trips\\\":[");
   for(int i=0;i<steps.size();i++){
    if(i>0)System.out.print(",");LegendStep step=steps.get(i);
    System.out.print("["+step.beginTime.getTime()/1000+","+step.endTime.getTime()/1000+","+step.getMilage()+","+step.getAverageSpeed()+","+step.getBeginPosition().getIndex()+","+step.getEndPosition().getIndex()+"]");
   }
   System.out.print("]}");
  }
  System.out.print("]");
 }
}''',encoding='utf-8')
