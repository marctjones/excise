/* Writes the JPEGs in this folder with the C libjpeg (IJG 9e) and decodes each with it, for
   LibJpegReferencePictureTests. The samples go to out/<name>.raw; the test holds their SHA-256.
   mkdir out; cc generate.c -ljpeg -o generate; ./generate   (against libjpeg 9e, not libjpeg-turbo) */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "jpeglib.h"
#define W 61
#define H 45
static JSAMPLE px(int x,int y,int c){ /* smooth, with hard edges and a little noise, so that samples clip */
  int v = c==0 ? x*4 : c==1 ? y*5 : c==2 ? (x+y)*2 : 255-(x*y)%200;
  if((x/11+y/9)%3==0) v = (c&1)?255:0; v += (x*31+y*17+c*7)%23; return v<0?0:v>255?255:v; }
typedef struct {const char*n;int comps;J_COLOR_SPACE in,jcs;int h,v,q,prog,rst,cut;} C;
static C cs[]={
 {"baseline-444",3,JCS_RGB,JCS_YCbCr,1,1,75,0,0,0},{"baseline-420",3,JCS_RGB,JCS_YCbCr,2,2,75,0,0,0},
 {"baseline-422",3,JCS_RGB,JCS_YCbCr,2,1,75,0,0,0},{"baseline-440",3,JCS_RGB,JCS_YCbCr,1,2,75,0,0,0},
 {"baseline-411",3,JCS_RGB,JCS_YCbCr,4,1,75,0,0,0},{"baseline-3x1",3,JCS_RGB,JCS_YCbCr,3,1,75,0,0,0},
 {"baseline-420-restarts",3,JCS_RGB,JCS_YCbCr,2,2,75,0,2,0},{"progressive-420",3,JCS_RGB,JCS_YCbCr,2,2,75,1,0,0},
 {"progressive-420-restarts",3,JCS_RGB,JCS_YCbCr,2,2,75,1,2,0},{"gray",1,JCS_GRAYSCALE,JCS_GRAYSCALE,1,1,90,0,0,0},
 {"rgb-untransformed",3,JCS_RGB,JCS_RGB,1,1,85,0,0,0},{"cmyk",4,JCS_CMYK,JCS_CMYK,1,1,75,0,0,0},
 {"ycck-420-progressive",4,JCS_CMYK,JCS_YCCK,2,2,75,1,0,0},{"quantization-16-bit",3,JCS_RGB,JCS_YCbCr,2,2,1,0,0,0},
 {"baseline-420-truncated",3,JCS_RGB,JCS_YCbCr,2,2,75,0,0,60},{"progressive-420-truncated",3,JCS_RGB,JCS_YCbCr,2,2,75,1,0,60},{0}};
int main(void){ for(C*c=cs;c->n;c++){ unsigned char*b=0;unsigned long n=0; struct jpeg_error_mgr e; struct jpeg_compress_struct z; z.err=jpeg_std_error(&e); jpeg_create_compress(&z); jpeg_mem_dest(&z,&b,&n);
 z.image_width=W;z.image_height=H;z.input_components=c->comps;z.in_color_space=c->in;jpeg_set_defaults(&z);jpeg_set_colorspace(&z,c->jcs);jpeg_set_quality(&z,c->q,c->q>1);
 z.comp_info[0].h_samp_factor=c->h;z.comp_info[0].v_samp_factor=c->v; if(c->comps==4&&c->jcs==JCS_YCCK){z.comp_info[3].h_samp_factor=c->h;z.comp_info[3].v_samp_factor=c->v;}
 z.do_fancy_downsampling=FALSE; if(c->prog)jpeg_simple_progression(&z); z.restart_interval=c->rst; jpeg_start_compress(&z,TRUE);
 JSAMPLE row[W*4];JSAMPROW r=row;for(int y=0;y<H;y++){for(int x=0;x<W;x++)for(int k=0;k<c->comps;k++)row[x*c->comps+k]=px(x,y,k);jpeg_write_scanlines(&z,&r,1);} jpeg_finish_compress(&z);
 if(c->cut)n=n*c->cut/100; char p[99];sprintf(p,"out/%s.jpg",c->n);FILE*f=fopen(p,"wb");fwrite(b,1,n,f);fclose(f);
 struct jpeg_decompress_struct d; d.err=jpeg_std_error(&e); jpeg_create_decompress(&d); jpeg_mem_src(&d,b,n); jpeg_read_header(&d,TRUE); d.out_color_space=c->comps==4?JCS_CMYK:c->comps==1?JCS_GRAYSCALE:JCS_RGB; d.do_block_smoothing=FALSE; jpeg_start_decompress(&d);
 sprintf(p,"out/%s.raw",c->n);f=fopen(p,"wb"); while(d.output_scanline<d.output_height){jpeg_read_scanlines(&d,&r,1);fwrite(row,1,W*c->comps,f);} fclose(f);jpeg_finish_decompress(&d);fprintf(stderr,"%s %lu warnings %ld\n",c->n,n,e.num_warnings);} }
