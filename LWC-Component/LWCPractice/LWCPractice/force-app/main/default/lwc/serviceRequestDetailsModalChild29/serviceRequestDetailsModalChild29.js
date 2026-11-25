import { api } from 'lwc';
import LightningModal  from 'lightning/modal';

export default class ServiceRequestDetailsModalChild29 extends LightningModal  {
         @api requestName;
         @api subject;
         @api priority;
         @api status;
    handleClose(){
          this.close('CLOSED');
    }
}